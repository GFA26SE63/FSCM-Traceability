using System.Globalization;
using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;

namespace Fscm.Traceability.Services;

public sealed class FactorySkuSyncSchedule
{
    public int Id { get; init; }
    public string Mode { get; init; } = "Interval";
    public int IntervalMinutes { get; init; }
    public string[] DailyTimes { get; init; } = [];
    public DateTimeOffset ChangedAt { get; init; }
    public DateTimeOffset? LastAttemptAt { get; init; }
}

public sealed record SaveSkuSyncSchedule(string Mode, int? IntervalMinutes, string[]? DailyTimes);
public sealed record SkuSyncScheduleView(string Mode, int? IntervalMinutes, string[] DailyTimes,
    DateTimeOffset NextRunAt, DateTimeOffset? LastSyncedAt, FactorySkuSyncRun? LastRun);

public sealed class FactorySkuSyncScheduleService(FactoryDbContext db, IConfiguration configuration, TimeProvider clock)
{
    public async Task<SkuSyncScheduleView> GetAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var schedule = await ReadAsync(ct) ?? Default(now);
        var lastSynced = await db.Set<FactorySkuMasterSnapshot>().Where(row => row.Id == 1)
            .Select(row => (DateTimeOffset?)row.SyncedAt).SingleOrDefaultAsync(ct);
        var lastRun = await db.Set<FactorySkuSyncRun>().AsNoTracking()
            .OrderByDescending(run => run.StartedAt).ThenByDescending(run => run.Id).FirstOrDefaultAsync(ct);
        return new(schedule.Mode, schedule.Mode == "Interval" ? schedule.IntervalMinutes : null, schedule.DailyTimes,
            NextRun(schedule), lastSynced, lastRun);
    }

    public async Task<SkuSyncScheduleView> SaveAsync(SaveSkuSyncSchedule request, CancellationToken ct)
    {
        var times = Array.Empty<string>();
        var minutes = 0;
        switch (request.Mode)
        {
            case "Interval" when request.IntervalMinutes is >= 1 and <= 10080:
                minutes = request.IntervalMinutes.Value;
                break;
            case "Interval":
                throw FactoryException.Validation("Nhập số phút lặp lại từ 1 đến 10.080.");
            case "Daily":
                times = (request.DailyTimes ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                if (times.Length == 0 || times.Any(time => !TimeOnly.TryParseExact(time, "HH:mm",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
                    throw FactoryException.Validation("Nhập ít nhất một giờ hợp lệ theo dạng HH:mm.");
                break;
            default:
                throw FactoryException.Validation("Chọn kiểu lịch đồng bộ.");
        }
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FACTORY_SKU_SYNC_SCHEDULE" ("Id", "Mode", "IntervalMinutes", "DailyTimes", "ChangedAt")
            VALUES (1, {request.Mode}, {minutes}, {times}, {now})
            ON CONFLICT ("Id") DO UPDATE SET "Mode" = EXCLUDED."Mode", "IntervalMinutes" = EXCLUDED."IntervalMinutes",
                "DailyTimes" = EXCLUDED."DailyTimes", "ChangedAt" = EXCLUDED."ChangedAt"
            """, ct);
        return await GetAsync(ct);
    }

    public async Task<bool> TryClaimDueRunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var schedule = await ReadAsync(ct);
        if (schedule is null)
        {
            var defaults = Default(now);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FACTORY_SKU_SYNC_SCHEDULE" ("Id", "Mode", "IntervalMinutes", "DailyTimes", "ChangedAt")
                VALUES (1, {defaults.Mode}, {defaults.IntervalMinutes}, {defaults.DailyTimes}, {defaults.ChangedAt})
                ON CONFLICT ("Id") DO NOTHING
                """, ct);
            schedule = (await ReadAsync(ct))!;
        }
        if (NextRun(schedule) > now) return false;
        // A single instance claims each due slot. A concurrent edit invalidates the claim.
        return await db.Set<FactorySkuSyncSchedule>().Where(row => row.Id == 1 &&
            row.ChangedAt == schedule.ChangedAt && row.LastAttemptAt == schedule.LastAttemptAt)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.LastAttemptAt, now), ct) == 1;
    }

    private static DateTimeOffset NextRun(FactorySkuSyncSchedule schedule)
    {
        if (schedule.Mode == "Interval")
        {
            return schedule.LastAttemptAt is { } last
                ? (last > schedule.ChangedAt ? last : schedule.ChangedAt).AddMinutes(schedule.IntervalMinutes)
                : schedule.ChangedAt;
        }
        var after = schedule.LastAttemptAt is { } attempt && attempt > schedule.ChangedAt ? attempt : schedule.ChangedAt;
        var local = after.ToOffset(TimeSpan.FromHours(7));
        foreach (var text in schedule.DailyTimes)
        {
            var time = TimeOnly.ParseExact(text, "HH:mm", CultureInfo.InvariantCulture);
            var slot = new DateTimeOffset(local.Date + time.ToTimeSpan(), local.Offset);
            if (slot > after) return slot.ToUniversalTime();
        }
        var first = TimeOnly.ParseExact(schedule.DailyTimes[0], "HH:mm", CultureInfo.InvariantCulture);
        return new DateTimeOffset(local.Date.AddDays(1) + first.ToTimeSpan(), local.Offset).ToUniversalTime();
    }

    private Task<FactorySkuSyncSchedule?> ReadAsync(CancellationToken ct) =>
        db.Set<FactorySkuSyncSchedule>().AsNoTracking().SingleOrDefaultAsync(row => row.Id == 1, ct);

    private FactorySkuSyncSchedule Default(DateTimeOffset now) => new()
    {
        Id = 1, IntervalMinutes = Math.Clamp(configuration.GetValue("CatalogSync:IntervalMinutes", 5), 1, 10080),
        ChangedAt = now
    };
}
