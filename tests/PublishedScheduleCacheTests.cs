using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Fscm.Traceability.Models;
using Microsoft.AspNetCore.DataProtection;
using Fscm.Traceability.Services;
using Microsoft.Extensions.Configuration;

public sealed class PublishedScheduleCacheTests
{
    private const string Key = "test-integration-key-not-in-production";
    private static readonly DateOnly Jan = new(2027, 1, 1);
    private static readonly DateOnly Feb = Jan.AddMonths(1);
    private static readonly PublishedScheduleLine Line = new(Jan, Guid.NewGuid(), "SKU1", "Sữa chua",
        Guid.NewGuid(), "WH", "Kho Bình Tân", 15, Guid.NewGuid(), Guid.NewGuid(), Jan, Jan.AddDays(1));

    private static string Digest(params PublishedScheduleLine[] rows) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows, JsonSerializerOptions.Web)));

    private static HttpResponseMessage Delta(char version, Dictionary<DateOnly, string> months,
        Dictionary<DateOnly, PublishedScheduleLine[]> changed, DateOnly[]? removed = null,
        Dictionary<DateOnly, DateOnly[]>? partialMonths = null) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(new
            { publication = new string(version, 64), months, changed, removed = removed ?? [], partialMonths }) };

    private static FscmGateway Gateway(HttpClient http, PublishedScheduleCache cache, string key = Key) =>
        new(http, new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Integration:ApiKey"] = key }).Build(), cache);

    [Fact]
    public async Task Cold_snapshot_then_empty_month_override_and_retirement_preserve_untouched_lines_across_clients()
    {
        var feb = Line with { Date = Feb, PlannedDispatchDate = Feb, ReadyAtWarehouseDate = Feb.AddDays(1),
            ScheduleId = Guid.NewGuid(), DistributionId = Guid.NewGuid() };
        var handler = new Handler(
            Delta('A', new() { [Jan] = Digest(Line), [Feb] = Digest(feb) }, new() { [Jan] = [Line], [Feb] = [feb] }),
            new(HttpStatusCode.NoContent),
            Delta('B', new() { [Jan] = Digest(), [Feb] = Digest(feb) }, new() { [Jan] = [] }),
            Delta('C', new() { [Jan] = Digest() }, [], [Feb]));
        var cache = new PublishedScheduleCache();
        using var http = new HttpClient(handler) { BaseAddress = new("https://fscm.test/") };
        var initial = await Gateway(http, cache).ActiveProductionSchedulesAsync(default);
        Assert.Equal([Line, feb], initial.Lines);
        initial.Lines[0] = feb; // Consumers cannot modify the cached arrays.
        Assert.Equal([Line, feb], (await Gateway(http, cache).ActiveProductionSchedulesAsync(default)).Lines);
        var updated = await Gateway(http, cache).ActiveProductionSchedulesAsync(default);
        Assert.Equal([Jan, Feb], updated.Months);
        Assert.Equal([feb], updated.Lines);
        var retired = await Gateway(http, cache).ActiveProductionSchedulesAsync(default);
        Assert.Equal([Jan], retired.Months);
        Assert.Empty(retired.Lines);
        Assert.Equal([null, new string('A', 64), new string('A', 64), new string('B', 64)], handler.Cursors);
    }

    [Fact]
    public async Task Partial_publications_replace_coverage_even_when_the_same_lines_are_reused()
    {
        var months = new Dictionary<DateOnly, string> { [Jan] = Digest(Line) };
        var handler = new Handler(
            Delta('A', months, new() { [Jan] = [Line] }, partialMonths: new() { [Jan] = [Jan] }),
            new(HttpStatusCode.NoContent),
            Delta('B', months, [], partialMonths: new() { [Jan] = [Jan, Jan.AddDays(1)] }),
            Delta('C', months, [], partialMonths: new() { [Jan] = [Jan.AddDays(1)] }), // Missing line date.
            Delta('D', months, [], partialMonths: new() { [Jan] = [Jan, Feb] }), // Wrong month.
            Delta('E', months, [], partialMonths: new() { [Feb] = [Feb] }), // Unknown month.
            new(HttpStatusCode.NoContent),
            Delta('F', months, []));
        using var http = new HttpClient(handler) { BaseAddress = new("https://fscm.test/") };
        var gateway = Gateway(http, new PublishedScheduleCache());
        Task<PublishedSchedule> Read() => gateway.ActiveProductionSchedulesAsync(default);
        var initial = await Read();
        initial.PartialMonths![Jan][0] = Feb;
        Assert.Equal([Jan], (await Read()).PartialMonths![Jan]);
        Assert.Equal([Jan, Jan.AddDays(1)], (await Read()).PartialMonths![Jan]);
        for (var i = 0; i < 3; i++)
            Assert.Equal(502, (await Assert.ThrowsAsync<FactoryException>(Read)).Status);
        Assert.Equal([Jan, Jan.AddDays(1)], (await Read()).PartialMonths![Jan]);
        Assert.Null((await Read()).PartialMonths);
    }

    [Fact]
    public async Task Incomplete_or_invalid_delta_and_unavailable_upstream_never_replace_good_rows()
    {
        var handler = new Handler(Delta('A', new() { [Jan] = Digest(Line) }, new() { [Jan] = [Line] }),
            Delta('B', [], []), // Missing explicit removal.
            Delta('C', new() { [Jan] = Digest() }, []), // Missing changed payload.
            Delta('D', new() { [Jan] = Digest(Line) }, new() { [Jan] = [] }), // Digest mismatch.
            new(HttpStatusCode.Forbidden), new(HttpStatusCode.BadGateway), new(HttpStatusCode.NoContent));
        using var http = new HttpClient(handler) { BaseAddress = new("https://fscm.test/") };
        var gateway = Gateway(http, new PublishedScheduleCache());
        Assert.Equal(Line, Assert.Single((await gateway.ActiveProductionSchedulesAsync(default)).Lines));
        foreach (var code in new[] { 502, 502, 502, 503, 503 })
            Assert.Equal(code, (await Assert.ThrowsAsync<FactoryException>(() => gateway.ActiveProductionSchedulesAsync(default))).Status);
        Assert.Equal(Line, Assert.Single((await gateway.ActiveProductionSchedulesAsync(default)).Lines));
        Assert.All(handler.Cursors.Skip(1), value => Assert.Equal(new string('A', 64), value));
    }

    [Fact]
    public async Task Never_reuse_cached_rows_for_a_different_endpoint()
    {
        var cache = new PublishedScheduleCache();
        var handler = new Handler(Delta('A', new() { [Jan] = Digest(Line) }, new() { [Jan] = [Line] }), new(HttpStatusCode.NoContent));
        using var first = new HttpClient(handler, false) { BaseAddress = new("https://one.test/") };
        using var second = new HttpClient(handler) { BaseAddress = new("https://two.test/") };
        await Gateway(first, cache).ActiveProductionSchedulesAsync(default);
        Assert.Equal(502, (await Assert.ThrowsAsync<FactoryException>(() => Gateway(second, cache).ActiveProductionSchedulesAsync(default))).Status);
        Assert.All(handler.Cursors, value => Assert.Null(value));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task Old_server_uses_the_original_authorized_endpoint(HttpStatusCode status)
    {
        var handler = new Handler(new(status), new(HttpStatusCode.OK) { Content = JsonContent.Create(new PublishedSchedule([Jan], [Line])) });
        using var http = new HttpClient(handler) { BaseAddress = new("https://fscm.test/") };
        Assert.Equal([Line], (await Gateway(http, new PublishedScheduleCache()).ActiveProductionSchedulesAsync(default)).Lines);
        Assert.Single(handler.Cursors);
    }

    [Fact]
    public async Task Restart_revalidates_the_encrypted_snapshot_and_fetches_only_changed_months()
    {
        var directory = Directory.CreateTempSubdirectory("fscm-interval-");
        try
        {
            var protection = new EphemeralDataProtectionProvider();
            var feb = Line with { Date = Feb, PlannedDispatchDate = Feb, ReadyAtWarehouseDate = Feb.AddDays(1),
                ScheduleId = Guid.NewGuid(), DistributionId = Guid.NewGuid() };
            var updated = Line with { CartonCount = 22 };
            var handler = new Handler(
                Delta('A', new() { [Jan] = Digest(Line), [Feb] = Digest(feb) }, new() { [Jan] = [Line], [Feb] = [feb] },
                    partialMonths: new() { [Jan] = [Jan, Jan.AddDays(3)] }),
                new(HttpStatusCode.NoContent),
                Delta('B', new() { [Jan] = Digest(updated), [Feb] = Digest(feb) }, new() { [Jan] = [updated] }),
                new(HttpStatusCode.ServiceUnavailable), new(HttpStatusCode.NoContent),
                Delta('C', new() { [Feb] = Digest(feb) }, new() { [Feb] = [feb] }));
            using var http = new HttpClient(handler) { BaseAddress = new("https://fscm.test/") };
            Task<PublishedSchedule> Restart() => Gateway(http, new PublishedScheduleCache(
                new PublishedScheduleCheckpoint(protection, directory.FullName))).ActiveProductionSchedulesAsync(default);

            Assert.Equal([Line, feb], (await Restart()).Lines);
            var file = Assert.Single(directory.GetFiles());
            var persisted = await File.ReadAllBytesAsync(file.FullName);
            Assert.DoesNotContain(Line.Sku, System.Text.Encoding.UTF8.GetString(persisted));
            Assert.DoesNotContain(Key, System.Text.Encoding.UTF8.GetString(persisted));
            var restarted = await Restart();
            Assert.Equal([Line, feb], restarted.Lines);
            Assert.Equal([Jan, Jan.AddDays(3)], restarted.PartialMonths![Jan]);
            Assert.Equal([updated, feb], (await Restart()).Lines);
            Assert.Equal(503, (await Assert.ThrowsAsync<FactoryException>(Restart)).Status);
            Assert.Equal([updated, feb], (await Restart()).Lines);
            await File.WriteAllBytesAsync(file.FullName, [1, 2, 3]);
            Assert.Equal([feb], (await Restart()).Lines);
            Assert.Equal([null, new string('A', 64), new string('A', 64), new string('B', 64), new string('B', 64), null],
                handler.Cursors);
            Assert.Equal([0, 2, 2, 2, 2, 0], handler.KnownMonths);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Unavailable_checkpoint_storage_still_accepts_live_publications()
    {
        var path = Path.GetTempFileName(); // A file in place of the directory.
        try
        {
            var handler = new Handler(Delta('A', new() { [Jan] = Digest(Line) }, new() { [Jan] = [Line] }),
                new(HttpStatusCode.NoContent));
            using var http = new HttpClient(handler) { BaseAddress = new("https://fscm.test/") };
            var cache = new PublishedScheduleCache(new PublishedScheduleCheckpoint(new EphemeralDataProtectionProvider(), path));
            var gateway = Gateway(http, cache);
            Assert.Equal([Line], (await gateway.ActiveProductionSchedulesAsync(default)).Lines);
            Assert.Equal([Line], (await gateway.ActiveProductionSchedulesAsync(default)).Lines);
            Assert.Equal([null, new string('A', 64)], handler.Cursors);
        }
        finally { File.Delete(path); }
    }

    private sealed class Handler(params HttpResponseMessage[] replies) : HttpMessageHandler
    {
        public List<string?> Cursors { get; } = [];
        public List<int> KnownMonths { get; } = [];
        private int index;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(Key, Assert.Single(request.Headers.GetValues("X-Traceability-Key")));
            Assert.Null(request.Headers.Authorization);
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("/api/v1/factory-traceability/production-schedules/changes", request.RequestUri!.PathAndQuery);
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                Cursors.Add(body.GetProperty("publication").GetString());
                Assert.Equal(JsonValueKind.Object, body.GetProperty("months").ValueKind);
                KnownMonths.Add(body.GetProperty("months").EnumerateObject().Count());
            }
            else
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/api/v1/factory-traceability/production-schedules/active", request.RequestUri!.PathAndQuery);
            }
            return replies[index++];
        }
    }
}
