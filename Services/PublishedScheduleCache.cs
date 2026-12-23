using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fscm.Traceability.Models;
using Microsoft.AspNetCore.DataProtection;

namespace Fscm.Traceability.Services;

// The typed HttpClient has a short lifetime. Keep one bounded, process-wide copy of the
// last verified publication so transient clients can request only changed months.
public sealed class PublishedScheduleCache(PublishedScheduleCheckpoint? checkpoint = null)
{
    private sealed record Delta(string Publication, Dictionary<DateOnly, string> Months,
        Dictionary<DateOnly, PublishedScheduleLine[]> Changed, DateOnly[] Removed,
        Dictionary<DateOnly, DateOnly[]>? PartialMonths = null);
    private sealed record Snapshot(string Scope, string Publication, Dictionary<DateOnly, string> Months,
        Dictionary<DateOnly, PublishedScheduleLine[]> Rows, PublishedSchedule Feed);

    private readonly SemaphoreSlim gate = new(1);
    private Snapshot? current;

    internal async Task<PublishedSchedule?> LoadAsync(HttpClient http, string key, CancellationToken ct)
    {
        var scope = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(http.BaseAddress + "\n" + key)));
        await gate.WaitAsync(ct);
        try
        {
            var previous = current?.Scope == scope ? current : null;
            if (previous is null && checkpoint is not null &&
                await checkpoint.ReadAsync<Delta>(scope, ct) is { } saved)
            {
                try { previous = Merge(scope, null, saved); }
                catch (FactoryException) { /* Invalid checkpoint. Fetch a fresh snapshot. */ }
            }
            using var request = new HttpRequestMessage(HttpMethod.Post,
                "api/v1/factory-traceability/production-schedules/changes");
            request.Headers.Add("X-Traceability-Key", key);
            request.Content = JsonContent.Create(new { Publication = previous?.Publication, Months = previous?.Months ?? [] });
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed)
                return null; // Older FSCM deployment. Only this case may request the legacy full feed.
            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                current = previous ?? throw Invalid();
                return Copy(current.Feed);
            }
            if ((int)response.StatusCode >= 500) throw FactoryException.FscmUnavailable();
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new FactoryException(503, "FSCM từ chối khóa kết nối lịch sản xuất. Kiểm tra cấu hình tích hợp.");
            if (response.StatusCode != HttpStatusCode.OK) throw Invalid();

            var delta = await response.Content.ReadFromJsonAsync<Delta>(ct) ?? throw Invalid();
            var next = Merge(scope, previous, delta);
            current = next;
            if (checkpoint is not null)
                await checkpoint.WriteAsync(scope, new Delta(next.Publication, next.Months, next.Rows, [], next.Feed.PartialMonths), ct);
            return Copy(next.Feed);
        }
        catch (HttpRequestException) { throw FactoryException.FscmUnavailable(); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw FactoryException.FscmUnavailable(); }
        finally { gate.Release(); }
    }

    private static Snapshot Merge(string scope, Snapshot? previous, Delta delta)
    {
        if (delta.Publication is not { Length: 64 } || delta.Months is null || delta.Changed is null ||
            delta.Removed is null || delta.Removed.Distinct().Count() != delta.Removed.Length ||
            delta.Months.Keys.Any(x => x.Day != 1) || delta.Changed.Keys.Any(x => !delta.Months.ContainsKey(x)))
            throw Invalid();

        // Absence from a partial response never means cancellation. Missing months must be
        // explicitly retired. A valid empty month still overrides the annual baseline.
        var rows = previous is null ? new Dictionary<DateOnly, PublishedScheduleLine[]>() : new(previous.Rows);
        foreach (var month in delta.Removed)
            if (delta.Months.ContainsKey(month) || !rows.Remove(month)) throw Invalid();
        foreach (var (month, digest) in delta.Months)
        {
            if (digest is not { Length: 64 }) throw Invalid();
            if (!delta.Changed.TryGetValue(month, out var replacement))
            {
                if (previous?.Months.GetValueOrDefault(month) != digest) throw Invalid();
                continue;
            }
            if (replacement is null || replacement.Any(x => x is null || x.Date.Year != month.Year || x.Date.Month != month.Month ||
                    x.ProductId == Guid.Empty || x.WarehouseId == Guid.Empty || x.DistributionId == Guid.Empty ||
                    x.ScheduleId == Guid.Empty || x.CartonCount <= 0 || x.PlannedDispatchDate < x.Date ||
                    x.ReadyAtWarehouseDate < x.PlannedDispatchDate) ||
                Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(replacement, JsonSerializerOptions.Web))) != digest)
                throw Invalid();
            rows[month] = replacement;
        }
        if (rows.Count != delta.Months.Count) throw Invalid();
        var months = rows.Keys.Order().ToArray();
        var lines = months.SelectMany(x => rows[x]).ToArray();
        if (lines.Select(x => x.DistributionId).Distinct().Count() != lines.Length ||
            lines.GroupBy(x => (x.Date, x.ProductId)).Any(group => group.Sum(x => (long)x.CartonCount) > int.MaxValue ||
                group.Select(x => x.ScheduleId).Distinct().Count() != 1 ||
                group.Select(x => x.WarehouseId).Distinct().Count() != group.Count()))
            throw Invalid();
        // Coverage comes with every delta, even when only zero-quantity days
        // were added and the hashes of the monthly rows have not changed.
        var feed = new PublishedSchedule(months, lines, delta.PartialMonths);
        feed.CoveredDays();
        return new(scope, delta.Publication, delta.Months, rows, feed);
    }

    private static PublishedSchedule Copy(PublishedSchedule feed) => new([.. feed.Months], [.. feed.Lines],
        feed.PartialMonths?.ToDictionary(x => x.Key, x => x.Value.ToArray()));
    private static FactoryException Invalid() => new(502, "FSCM trả dữ liệu thay đổi lịch sản xuất không hợp lệ.");
}

// A checkpoint only supplies the cursor for the next authorized request. It never
// permits offline use. Protection is scoped to the server and integration key.
public sealed class PublishedScheduleCheckpoint(IDataProtectionProvider protection, string? directory = null)
{
    private readonly string? root = directory ?? AzureDirectory();

    private static string? AzureDirectory()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WEBSITE_SITE_NAME"))
            && !string.IsNullOrWhiteSpace(home) && Path.IsPathFullyQualified(home)
            ? Path.Combine(home, "data", "fscm-sync") : null;
    }

    private static bool Unavailable(Exception e) => e is IOException or UnauthorizedAccessException
        or CryptographicException or JsonException or InvalidOperationException or NotSupportedException
        or System.Security.SecurityException or ArgumentException;

    internal async Task<T?> ReadAsync<T>(string scope, CancellationToken ct) where T : class
    {
        if (root is null) return null;
        try
        {
            var bytes = await File.ReadAllBytesAsync(Path.Combine(root, scope + ".bin"), ct);
            var protector = protection.CreateProtector("Fscm.Traceability.PublishedSchedule.v1", scope);
            return JsonSerializer.Deserialize<T>(protector.Unprotect(bytes));
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    internal async Task WriteAsync<T>(string scope, T cursor, CancellationToken ct)
    {
        if (root is null) return;
        try
        {
            Directory.CreateDirectory(root);
            var target = Path.Combine(root, scope + ".bin");
            var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var protector = protection.CreateProtector("Fscm.Traceability.PublishedSchedule.v1", scope);
            var payload = protector.Protect(JsonSerializer.SerializeToUtf8Bytes(cursor));
            try
            {
                await File.WriteAllBytesAsync(temp, payload, ct);
                File.Move(temp, target, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception e) when (Unavailable(e)) { /* The verified in-memory snapshot is sufficient. */ }
    }
}
