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
            var daily = period == "day" ? actual.Single() : null;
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
                // Mã lịch tại nhà máy có thể khác mã FSCM khi giữ liên kết với lô cũ.
                ProductionScheduleId = daily?.Id,
                PublishedVersion = daily?.PublishedVersion,
                SupplementalQuantity = actual.Sum(x => (long)x.SupplementalQuantity),
                RemainingQuantity = actual.Sum(x => Math.Max(0L, (long)x.PublishedCartonCount - x.ProducedQuantity)),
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

    public Task<FactoryProductionSchedule[]> AvailableSchedulesAsync(Guid productId, CancellationToken ct, bool includeCompleted = false) => AtomicResult(async () =>
    {
        await ApplyPublishedSchedulesAsync(ct);
        var plans = await source.Set<FactoryProductionSchedule>().AsNoTracking().Where(x => x.ProductId == productId &&
            x.PublishedVersion > 0 && x.Status != "Cancelled" && x.PublishedCartonCount > 0).OrderBy(x => x.StartDate).ToArrayAsync(ct);
        await ScheduleActualsAsync(plans, ct);
        return includeCompleted ? plans : plans.Where(x => x.ProducedQuantity < x.PublishedCartonCount).ToArray();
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
            .Select(g => new { Id = g.Key, Planned = g.Count(c => !c.IsSupplemental), Extra = g.Count(c => c.IsSupplemental) })
            .ToDictionaryAsync(x => x.Id, ct);
        var supplements = await source.Set<FactoryReceiptSupplement>().AsNoTracking()
            .Where(x => pids.Contains(x.ReceivedPalletId) || pids.Contains(x.OriginalPalletId)).ToArrayAsync(ct);
        var palletsByPlan = pallets.ToLookup(x => x.PlanId);
        var supplementsByPallet = supplements.ToLookup(x => x.ReceivedPalletId);
        var replacementsByOriginal = supplements.Where(x => x.OriginalPalletId != x.ReceivedPalletId).ToLookup(x => x.OriginalPalletId);
        // Chỉ tra CID ngoài lịch cho biên bản cần đối chiếu. Lô thủ công không thuộc
        // lịch nào cũng có thể bù thiếu theo phiếu, giống thùng bổ sung ở lịch khác.
        var inspected = pallets.Where(x => x.Pallet.ReceiptInspectionJson is not null && cartonCounts.GetValueOrDefault(x.Pallet.Id)?.Extra > 0)
            .Select(x => x.Pallet.Id).Union(replacementsByOriginal.SelectMany(g => g.Select(x => x.ReceivedPalletId))).ToArray();
        HashSet<string> unplannedCodes = inspected.Length == 0 ? [] : await (
            from c in source.Set<FactoryCarton>()
            join p in source.Set<FactoryPallet>() on c.PalletId equals p.Id
            join b in source.Set<FactoryProductionBatch>() on p.ProductionBatchId equals b.Id
            where inspected.Contains(c.PalletId) && (c.IsSupplemental || b.ProductionScheduleId == null)
            select c.Code).ToHashSetAsync(ct);
        foreach (var plan in plans)
        {
            plan.ProducedQuantity = 0; plan.SupplementalQuantity = 0; plan.DispatchedQuantity = 0; plan.ReceivedQuantity = 0;
            var receivedByWarehouse = new Dictionary<Guid, int>();
            foreach (var item in palletsByPlan[plan.Id])
            {
                var p = item.Pallet;
                if (!cartonCounts.TryGetValue(p.Id, out var counts)) continue;
                var cartonCount = counts.Planned;
                plan.SupplementalQuantity += counts.Extra;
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
                    physicalCount = physical.Count(code => !unplannedCodes.Contains(code));
                    foreach (var row in replacementsByOriginal[p.Id])
                    {
                        // Hàng hỏng đã được kiểm đếm. Chỉ khép phần thiếu của lịch gốc khi
                        // kho thực nhận hàng bù, trừ thùng theo lịch đã tính trên pallet nhận.
                        var missing = row.CoveredCartonCodes.Count(code => !physical.Contains(code) && !unplannedCodes.Contains(code));
                        var plannedReceived = row.ReceivedCartonCodes.Count(code => !unplannedCodes.Contains(code));
                        physicalCount += Math.Max(0, missing - plannedReceived);
                    }
                    physicalCount = Math.Min(cartonCount, physicalCount);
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
                    row.ReadyAtWarehouseDate, plan.Id, plan.PublishedVersion, row.Status, row.Quantity, received) { ProductionDate = plan.StartDate });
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
            {
                if (request.ExpectedPublishedVersion.HasValue)
                    throw FactoryException.Conflict("Lịch đã thay đổi hoặc bị thu hồi. Tải lại lịch trước khi cấp mã.");
                throw FactoryException.Validation("Chọn kế hoạch đã phát hành đúng SKU.");
            }
        }
        else
        {
            var matches = await source.Set<FactoryProductionSchedule>().AsNoTracking().Where(x => x.ProductId == request.ProductId && x.Period == "day" &&
                x.StartDate == request.ProductionDate && x.PublishedVersion > 0 && x.Status != "Cancelled").ToArrayAsync(ct);
            plan = matches.Length == 1 ? matches[0] : null;
        }
        if (request.ExpectedPublishedVersion is { } version && plan?.PublishedVersion != version)
            throw FactoryException.Conflict("Lịch đã thay đổi. Tải lại lịch và kiểm tra số thùng trước khi cấp mã.");
        var extra = request.SupplementalCartonCount ?? 0;
        if (plan is null)
        {
            if (extra > 0) throw FactoryException.Validation("Chọn lịch đã phát hành để ghi nhận sản xuất bổ sung.");
            return null; // Vẫn cho phép tạo lô tự do như trước khi không có lịch phù hợp.
        }

        // Có thể sản xuất riêng cả lô bổ sung dù lịch vẫn chưa đủ.
        if (extra == request.CartonCount) return plan.Id;
        var produced = await (from c in source.Set<FactoryCarton>() join p in source.Set<FactoryPallet>() on c.PalletId equals p.Id
            join b in source.Set<FactoryProductionBatch>() on p.ProductionBatchId equals b.Id
            where b.ProductionScheduleId == plan.Id && !c.IsSupplemental select c.Id).CountAsync(ct);
        var remaining = Math.Max(0, plan.PublishedCartonCount - produced);
        var overflow = Math.Max(0, request.CartonCount - remaining);
        if (extra != overflow)
        {
            if (request.SupplementalCartonCount is null)
                throw FactoryException.Validation($"Lịch còn {remaining} thùng. Xác nhận {overflow} thùng bổ sung và chọn lý do để cấp mã.");
            throw FactoryException.Conflict($"Lịch còn {remaining} thùng. Tải lại lịch và xác nhận phần bổ sung trước khi cấp mã.");
        }
        return plan.Id;
    }
}
