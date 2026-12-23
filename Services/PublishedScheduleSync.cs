using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;

namespace Fscm.Traceability.Services;

public sealed partial class ProductionService
{
    // This projection supplies the existing batch foreign key and delivery commitments.
    // Every caller uses a transaction. Serialize pulls before fetching to avoid applying an older feed last.
    private async Task<PublishedSchedule> ApplyPublishedSchedulesAsync(CancellationToken ct)
    {
        await source.Database.ExecuteSqlRawAsync("LOCK TABLE \"FACTORY_PRODUCTION_SCHEDULE\" IN SHARE ROW EXCLUSIVE MODE", ct);
        var feed = await fscm.ActiveProductionSchedulesAsync(ct);
        var covered = feed.CoveredDays();
        if (feed.Lines.Any(x => x.CartonCount <= 0 ||
                x.ProductId == Guid.Empty || x.WarehouseId == Guid.Empty || x.ScheduleId == Guid.Empty || x.DistributionId == Guid.Empty ||
                x.PlannedDispatchDate < x.Date || x.ReadyAtWarehouseDate < x.PlannedDispatchDate) ||
            feed.Lines.Select(x => x.DistributionId).Distinct().Count() != feed.Lines.Length)
            throw new FactoryException(502, "Dữ liệu lịch sản xuất từ FSCM không hợp lệ.");

        var now = clock.GetUtcNow();
        var existing = await source.Set<FactoryProductionSchedule>().ToArrayAsync(ct);
        var daily = existing.Where(x => x.Period == "day").ToDictionary(x => (x.StartDate, x.ProductId));
        var active = new HashSet<Guid>();
        foreach (var group in feed.Lines.GroupBy(x => (x.Date, x.ProductId)))
        {
            var line = group.First();
            var total = group.Sum(x => (long)x.CartonCount);
            if (total > int.MaxValue || group.Any(x => x.ScheduleId != line.ScheduleId) ||
                group.Select(x => x.WarehouseId).Distinct().Count() != group.Count())
                throw new FactoryException(502, "FSCM trả lịch SKU hoặc phân bổ kho không hợp lệ.");

            if (!daily.TryGetValue(group.Key, out var plan))
            {
                plan = new() { Id = line.ScheduleId, Period = "day", StartDate = line.Date, ProductId = line.ProductId, Version = 0 };
                source.Add(plan);
            }
            // Reuse a matching legacy day ID so previously issued batches keep all receipt evidence.
            active.Add(plan.Id);
            var rows = group.OrderBy(x => x.DistributionId)
                .Select(x => new ProductionDistribution(x.DistributionId, x.WarehouseId, x.CartonCount,
                    x.PlannedDispatchDate, x.ReadyAtWarehouseDate)).ToArray();
            if (plan.IsMasterPlan && plan.Status == "Published" && plan.Sku == line.Sku &&
                plan.ProductName == line.ProductName && plan.Distributions.SequenceEqual(rows)) continue;

            var ids = rows.Select(x => x.Id).ToHashSet();
            var retired = plan.ReleasedDistributions.Where(x => !ids.Contains(x.Id)).Select(x => x with { Status = "Cancelled" });
            plan.IsMasterPlan = true;
            plan.Sku = line.Sku;
            plan.ProductName = line.ProductName;
            plan.Status = "Published";
            plan.PublishedVersion = ++plan.Version;
            plan.PublishedCartonCount = plan.CartonCount = (int)total;
            plan.Distributions = rows;
            plan.ReleasedDistributions = rows.Concat(retired).ToArray();
            plan.DestinationWarehouseId = rows.Length == 1 ? rows[0].DestinationWarehouseId : null;
            plan.ReadyAtWarehouseDate = rows.Length == 1 ? rows[0].ReadyAtWarehouseDate : null;
            plan.UpdatedAt = now;
            plan.UpdatedByUserId = Guid.Empty;
        }

        // Retire legacy releases only on an actual intersection with the published days.
        // Weekly/monthly/yearly totals cannot be prorated safely on partial overlap.
        foreach (var plan in existing)
        {
            if (active.Contains(plan.Id) || plan.PublishedVersion == 0 || plan.Status == "Cancelled" ||
                (!plan.IsMasterPlan && !OverlapsMasterSchedule(plan, covered))) continue;
            plan.Status = "Cancelled";
            plan.PublishedVersion = ++plan.Version;
            plan.PublishedCartonCount = 0;
            plan.ReleasedDistributions = plan.ReleasedDistributions.Select(x => x with { Status = "Cancelled" }).ToArray();
            plan.UpdatedAt = now;
            plan.UpdatedByUserId = Guid.Empty;
        }
        await source.SaveChangesAsync(ct);
        return feed;
    }

    private static bool OverlapsMasterSchedule(FactoryProductionSchedule plan, HashSet<DateOnly> covered)
    {
        var last = PeriodEnd(plan.Period, plan.StartDate);
        for (var day = plan.StartDate.DayNumber; day <= last.DayNumber; day++)
            if (covered.Contains(DateOnly.FromDayNumber(day))) return true;
        return false;
    }
}
