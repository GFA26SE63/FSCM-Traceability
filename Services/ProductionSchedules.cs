using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;

namespace Fscm.Traceability.Services;

public sealed partial class ProductionService
{
    internal static DateOnly PeriodStart(string period, DateOnly date) => period switch
    {
        "day" => date,
        "week" => date.AddDays(-(((int)date.DayOfWeek + 6) % 7)),
        "month" => new DateOnly(date.Year, date.Month, 1),
        "year" => new DateOnly(date.Year, 1, 1),
        _ => throw FactoryException.Validation("Chọn kỳ sản xuất theo ngày, tuần, tháng hoặc năm.")
    };

    private static DateOnly PeriodEnd(string period, DateOnly from) => period switch
    {
        "week" => from.AddDays(Math.Min(6, DateOnly.MaxValue.DayNumber - from.DayNumber)),
        "month" => new DateOnly(from.Year, from.Month, DateTime.DaysInMonth(from.Year, from.Month)),
        "year" => new DateOnly(from.Year, 12, 31),
        _ => from
    };

    public Task<ProductionSchedule> SchedulesAsync(string period, DateOnly date, CancellationToken ct) => AtomicResult(async () =>
    {
        var from = PeriodStart(period, date);
        var to = PeriodEnd(period, from);
        var feed = await ApplyPublishedSchedulesAsync(ct);
        var lines = feed.Lines.Where(x => x.Date >= from && x.Date <= to).ToArray();
        if (lines.Length == 0) return new ProductionSchedule(from, to, 0, [], []);
        var plans = await source.Set<FactoryProductionSchedule>().AsNoTracking()
            .Where(x => x.IsMasterPlan && x.Status == "Published" && x.StartDate >= from && x.StartDate <= to)
            .ToArrayAsync(ct);
        await ScheduleActualsAsync(plans, ct);
        var byProduct = plans.ToLookup(x => x.ProductId);
        var received = plans.SelectMany(x => x.ActualDistributions).ToDictionary(x => x.Id, x => x.ReceivedQuantity);
        var productIds = lines.Select(x => x.ProductId).Distinct().ToArray();
        var packaging = await source.Set<FactorySkuPackagingSpec>().AsNoTracking()
            .Where(x => productIds.Contains(x.ProductId)).ToDictionaryAsync(x => x.ProductId, x => (int?)x.UnitsPerCarton, ct);

        var days = lines.GroupBy(x => x.Date).OrderBy(g => g.Key)
            .Select(g => new ScheduledDay(g.Key, g.Select(x => x.ProductId).Distinct().Count(), g.Sum(x => (long)x.CartonCount)))
            .ToArray();
        var products = lines.GroupBy(x => x.ProductId).Select(group =>
        {
            var product = group.First();
            var actual = byProduct[group.Key];
            var destinations = group.GroupBy(x => x.WarehouseId).Select(warehouse =>
            {
                var entry = warehouse.First();
                return new ScheduledDestination(warehouse.Key, entry.WarehouseCode, entry.WarehouseName,
                    warehouse.Sum(x => (long)x.CartonCount), warehouse.Sum(x => (long)received.GetValueOrDefault(x.DistributionId)),
                    period == "day" ? entry.PlannedDispatchDate : null, period == "day" ? entry.ReadyAtWarehouseDate : null);
            }).OrderBy(w => w.WarehouseCode).ToArray();
            return new ScheduledProduct(group.Key, product.Sku, product.ProductName, packaging.GetValueOrDefault(group.Key),
                group.Sum(x => (long)x.CartonCount), actual.Sum(x => (long)x.ProducedQuantity),
                actual.Sum(x => (long)x.DispatchedQuantity), actual.Sum(x => (long)x.ReceivedQuantity), destinations)
            {
                Buckets = ScheduleBuckets(group, period, from, to)
            };
        }).OrderBy(p => p.Sku).ToArray();
        return new ProductionSchedule(from, to, days.Sum(x => x.CartonCount), days, products);
    }, ct);

    // The published lines are already scoped to one SKU and the selected period.
    // A week crossing a month boundary contributes only its in-month days.
    private static ScheduleBucket[] ScheduleBuckets(IEnumerable<PublishedScheduleLine> lines, string period,
        DateOnly from, DateOnly to)
    {
        if (period == "day") return [];
        var unit = period switch { "year" => "month", "month" => "week", _ => "day" };
        return lines.GroupBy(x => PeriodStart(unit, x.Date)).OrderBy(g => g.Key).Select(group =>
        {
            var start = group.Key < from ? from : group.Key;
            var end = PeriodEnd(unit, group.Key);
            var destinations = group.GroupBy(x => x.WarehouseId).OrderBy(w => w.First().WarehouseCode)
                .Select(w => new ScheduleBucketDestination(w.Key, w.Sum(x => (long)x.CartonCount))).ToArray();
            return new ScheduleBucket(start, end > to ? to : end, destinations.Sum(x => x.CartonCount), destinations);
        }).ToArray();
    }

    public Task<FactoryProductionSchedule[]> AvailableSchedulesAsync(Guid productId, CancellationToken ct) => AtomicResult(async () =>
    {
        await ApplyPublishedSchedulesAsync(ct);
        var plans = await source.Set<FactoryProductionSchedule>().AsNoTracking().Where(x => x.ProductId == productId &&
            x.PublishedVersion > 0 && x.Status != "Cancelled" && x.PublishedCartonCount > 0).OrderBy(x => x.StartDate).ToArrayAsync(ct);
        return (await ScheduleActualsAsync(plans, ct)).Where(x => x.ProducedQuantity < x.PublishedCartonCount).ToArray();
    }, ct);

    // Keep received and cancelled releases in the feed to reconcile existing delivery commitments.
    public Task<ProductionSupply[]> DeliverySupplyAsync(DateOnly from, CancellationToken ct) => AtomicResult(async () =>
    {
        await ApplyPublishedSchedulesAsync(ct);
        var plans = await source.Set<FactoryProductionSchedule>().AsNoTracking().Where(x => x.PublishedVersion > 0).ToArrayAsync(ct);
        await ScheduleActualsAsync(plans, ct);
        return plans.SelectMany(x => x.ActualDistributions).OrderBy(x => x.ReadyAtWarehouseDate).ThenBy(x => x.Id).ToArray();
    }, ct);

    private async Task<FactoryProductionSchedule[]> ScheduleActualsAsync(FactoryProductionSchedule[] plans, CancellationToken ct)
    {
        if (plans.Length == 0) return plans;
        var ids = plans.Select(x => x.Id).ToArray();
        var pallets = await (from p in source.Set<FactoryPallet>().AsNoTracking()
            join b in source.Set<FactoryProductionBatch>().AsNoTracking() on p.ProductionBatchId equals b.Id
            where b.ProductionScheduleId.HasValue && ids.Contains(b.ProductionScheduleId.Value)
            select new { Pallet = p, PlanId = b.ProductionScheduleId!.Value }).ToArrayAsync(ct);
        var pids = pallets.Select(x => x.Pallet.Id).ToArray();
        var cartonCounts = await source.Set<FactoryCarton>().Where(x => pids.Contains(x.PalletId)).GroupBy(x => x.PalletId)
            .Select(x => new { Id = x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        var supplements = await source.Set<FactoryReceiptSupplement>().AsNoTracking().Where(x => pids.Contains(x.ReceivedPalletId)).ToArrayAsync(ct);
        var palletsByPlan = pallets.ToLookup(x => x.PlanId);
        var supplementsByPallet = supplements.ToLookup(x => x.ReceivedPalletId);
        foreach (var plan in plans)
        {
            plan.ProducedQuantity = 0; plan.DispatchedQuantity = 0; plan.ReceivedQuantity = 0;
            var receivedByWarehouse = new Dictionary<Guid, int>();
            foreach (var item in palletsByPlan[plan.Id])
            {
                var p = item.Pallet;
                var cartonCount = cartonCounts.GetValueOrDefault(p.Id);
                plan.ProducedQuantity += cartonCount;
                if (p.Status is "Dispatched" or "Received") plan.DispatchedQuantity += cartonCount;
                if (p.Status != "Received" || p.DestinationWarehouseId is not { } warehouse) continue;
                var physicalCount = cartonCount;
                if (p.ReceiptInspectionJson is not null)
                {
                    var physical = ReceiptInspection.Read(p.ReceiptInspectionJson).Where(x => x.Disposition != "Missing")
                        .Select(x => x.CartonCode).ToHashSet(StringComparer.Ordinal);
                    // Supplements are validated against the original inspection; count each received CID once.
                    physical.UnionWith(supplementsByPallet[p.Id].SelectMany(x => x.ReceivedCartonCodes));
                    physicalCount = Math.Min(cartonCount, physical.Count);
                }
                plan.ReceivedQuantity += physicalCount;
                receivedByWarehouse[warehouse] = receivedByWarehouse.GetValueOrDefault(warehouse) + physicalCount;
            }
            var result = new List<ProductionSupply>();
            // Reassigning a warehouse must not promise cartons already physically received elsewhere.
            var remaining = Math.Max(0, plan.PublishedCartonCount - plan.ReceivedQuantity);
            // Allocate receipts deterministically across distributions without subtracting them twice.
            foreach (var row in plan.ReleasedDistributions.OrderBy(x => x.Status == "Cancelled").ThenBy(x => x.ReadyAtWarehouseDate).ThenBy(x => x.Id))
            {
                var received = Math.Min(row.Quantity, receivedByWarehouse.GetValueOrDefault(row.DestinationWarehouseId));
                receivedByWarehouse[row.DestinationWarehouseId] = receivedByWarehouse.GetValueOrDefault(row.DestinationWarehouseId) - received;
                var available = row.Status == "Cancelled" ? 0 : Math.Min(remaining, row.Quantity - received);
                remaining -= available;
                result.Add(new(row.Id, plan.ProductId, row.DestinationWarehouseId, available,
                    row.ReadyAtWarehouseDate, plan.Id, plan.PublishedVersion, row.Status, row.Quantity, received));
            }
            plan.ActualDistributions = result.ToArray();
        }
        return plans;
    }

    private async Task<Guid?> ResolveProductionScheduleAsync(SimulateProductionRequest request, CancellationToken ct)
    {
        FactoryProductionSchedule? plan;
        if (request.ProductionScheduleId is { } explicitId)
        {
            plan = await source.Set<FactoryProductionSchedule>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == explicitId, ct);
            if (plan is null || plan.ProductId != request.ProductId || plan.PublishedVersion == 0 || plan.Status == "Cancelled")
                throw FactoryException.Validation("Chọn kế hoạch đã phát hành đúng SKU.");
        }
        else
        {
            var matches = await source.Set<FactoryProductionSchedule>().AsNoTracking().Where(x => x.ProductId == request.ProductId && x.Period == "day" &&
                x.StartDate == request.ProductionDate && x.PublishedVersion > 0 && x.Status != "Cancelled").ToArrayAsync(ct);
            plan = matches.Length == 1 ? matches[0] : null;
        }
        if (plan is null) return null; // Legacy ad-hoc production remains valid.
        var produced = await (from c in source.Set<FactoryCarton>() join p in source.Set<FactoryPallet>() on c.PalletId equals p.Id
            join b in source.Set<FactoryProductionBatch>() on p.ProductionBatchId equals b.Id where b.ProductionScheduleId == plan.Id select c.Id).CountAsync(ct);
        if ((long)produced + request.CartonCount > plan.PublishedCartonCount) throw FactoryException.Validation("Số thùng vượt tổng sản xuất đã phát hành còn lại của kế hoạch.");
        return plan.Id;
    }
}
