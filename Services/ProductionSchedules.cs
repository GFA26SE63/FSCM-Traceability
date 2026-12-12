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

    public async Task<FactoryProductionSchedule[]> SchedulesAsync(string period, DateOnly date, CancellationToken ct)
    {
        var start = PeriodStart(period, date);
        return await ScheduleActualsAsync(await source.Set<FactoryProductionSchedule>().AsNoTracking()
            .Where(x => x.Period == period && x.StartDate == start).OrderBy(x => x.Sku).ToArrayAsync(ct), ct);
    }

    public async Task<FactoryProductionSchedule[]> ScheduleCalendarAsync(DateOnly month, CancellationToken ct)
    {
        var first = PeriodStart("month", month);
        var last = new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
        var firstWeek = PeriodStart("week", first);
        var firstYear = PeriodStart("year", first);
        return await ScheduleActualsAsync(await source.Set<FactoryProductionSchedule>().AsNoTracking()
            .Where(x => x.Period == "day" && x.StartDate >= first && x.StartDate <= last
                || x.Period == "week" && x.StartDate >= firstWeek && x.StartDate <= last
                || x.Period == "month" && x.StartDate == first
                || x.Period == "year" && x.StartDate == firstYear)
            .OrderBy(x => x.StartDate).ThenBy(x => x.Period).ThenBy(x => x.Sku).ToArrayAsync(ct), ct);
    }

    public async Task<FactoryProductionSchedule[]> AvailableSchedulesAsync(Guid productId, CancellationToken ct)
    {
        var plans = await source.Set<FactoryProductionSchedule>().AsNoTracking().Where(x => x.ProductId == productId &&
            x.PublishedVersion > 0 && x.Status != "Cancelled" && x.PublishedCartonCount > 0).OrderBy(x => x.StartDate).ToArrayAsync(ct);
        return (await ScheduleActualsAsync(plans, ct)).Where(x => x.ProducedQuantity < x.PublishedCartonCount).ToArray();
    }

    public Task<FactoryProductionSchedule> SaveScheduleAsync(SaveProductionSchedule request, Guid actor, string token, CancellationToken ct) =>
        AtomicResult(async () =>
        {
            if (request.CartonCount is < 1 or > 9999 || request.Date == DateOnly.MinValue)
                throw FactoryException.Validation("Chọn ngày và nhập số thùng dự kiến từ 1 đến 9.999.");
            var start = PeriodStart(request.Period, request.Date);
            var product = await fscm.ProductAsync(request.ProductId, token, ct);
            if (product.Id != request.ProductId || product.Status != "Published") throw FactoryException.Validation("Chọn SKU đang phát hành.");
            var schedule = await source.Set<FactoryProductionSchedule>().SingleOrDefaultAsync(x =>
                x.Period == request.Period && x.StartDate == start && x.ProductId == product.Id, ct);
            if (schedule is null)
            {
                if (request.ExpectedVersion.HasValue) throw FactoryException.Conflict("Lịch đã thay đổi; tải lại.");
                if (!await source.Set<FactorySkuPackagingSpec>().AnyAsync(x => x.ProductId == product.Id, ct))
                    throw FactoryException.Validation("Khai báo số sản phẩm/carton cho SKU trước khi lên lịch.");
                schedule = new() { Id = Guid.NewGuid(), Period = request.Period, StartDate = start,
                    ProductId = product.Id, Sku = product.Sku, ProductName = product.Name };
                source.Add(schedule);
            }
            else
            {
                if ((request.ExpectedVersion.HasValue || schedule.PublishedVersion > 0) && request.ExpectedVersion != schedule.Version)
                    throw FactoryException.Conflict("Lịch đã thay đổi; tải lại trước khi lưu.");
                schedule.Version++;
            }
            var rows = request.Distributions;
            if (rows is null)
            {
                if (request.DestinationWarehouseId.HasValue != request.ReadyAtWarehouseDate.HasValue)
                    throw FactoryException.Validation("Chọn cả kho đích và ngày sẵn sàng tại kho.");
                rows = request.DestinationWarehouseId is { } warehouseId
                    ? [new(schedule.Distributions.FirstOrDefault()?.Id ?? schedule.Id, warehouseId, request.CartonCount, start, request.ReadyAtWarehouseDate!.Value)] : [];
            }
            rows = rows.Select(x => x with { Id = x.Id == Guid.Empty ? Guid.NewGuid() : x.Id, Status = "Published" }).ToArray();
            await ValidateDistributionsAsync(rows, request.CartonCount, start, token, ct);
            var otherPlans = await source.Set<FactoryProductionSchedule>().AsNoTracking().Where(x => x.Id != schedule.Id).ToArrayAsync(ct);
            var ownedIds = otherPlans.SelectMany(x => x.Distributions.Concat(x.ReleasedDistributions)).Select(x => x.Id).ToHashSet();
            if (rows.Any(x => ownedIds.Contains(x.Id))) throw FactoryException.Validation("Mã phân phối đã thuộc kế hoạch khác.");
            schedule.CartonCount = request.CartonCount;
            schedule.Distributions = rows;
            schedule.DestinationWarehouseId = rows.Length == 1 ? rows[0].DestinationWarehouseId : null;
            schedule.ReadyAtWarehouseDate = rows.Length == 1 ? rows[0].ReadyAtWarehouseDate : null;
            schedule.Status = schedule.PublishedVersion > 0 ? "PendingChanges" : "Draft";
            schedule.UpdatedByUserId = actor; schedule.UpdatedAt = clock.GetUtcNow();
            await source.SaveChangesAsync(ct);
            return schedule;
        }, ct);

    private async Task ValidateDistributionsAsync(ProductionDistribution[] rows, int total, DateOnly start, string token, CancellationToken ct)
    {
        if (rows.Length > 100 || rows.Select(x => x.Id).Distinct().Count() != rows.Length || rows.Sum(x => (long)x.Quantity) > total ||
            rows.Any(x => x.DestinationWarehouseId == Guid.Empty || x.Quantity < 1 || x.PlannedDispatchDate < start || x.ReadyAtWarehouseDate < x.PlannedDispatchDate))
            throw FactoryException.Validation("Phân phối cần mã riêng, kho hợp lệ, số thùng dương; tổng không vượt kế hoạch. Ngày xuất không trước kỳ sản xuất; ngày sẵn sàng không trước ngày xuất.");
        foreach (var id in rows.Select(x => x.DestinationWarehouseId).Distinct())
        {
            var warehouse = await fscm.WarehouseAsync(id, token, ct);
            if (warehouse.Id != id || !warehouse.IsActive) throw FactoryException.Validation("Kho đích không hoạt động.");
        }
    }

    public Task<FactoryProductionSchedule> PublishScheduleAsync(Guid id, ScheduleVersionRequest request, Guid actor, string token, CancellationToken ct) => AtomicResult(async () =>
    {
        var schedule = await VersionedScheduleAsync(id, request, ct);
        if (schedule.Status is not ("Draft" or "PendingChanges")) throw FactoryException.Conflict("Chỉ phát hành bản nháp hoặc thay đổi đang chờ.");
        var product = await fscm.ProductAsync(schedule.ProductId, token, ct);
        if (product.Id != schedule.ProductId || product.Status != "Published") throw FactoryException.Validation("SKU không còn phát hành.");
        await ValidateDistributionsAsync(schedule.Distributions, schedule.CartonCount, schedule.StartDate, token, ct);
        var previousRelease = schedule.ReleasedDistributions;
        schedule.ReleasedDistributions = schedule.Distributions;
        await ScheduleActualsAsync([schedule], ct);
        schedule.ReleasedDistributions = previousRelease;
        if (schedule.CartonCount < schedule.ProducedQuantity ||
            schedule.ActualDistributions.Sum(x => x.Quantity) > Math.Max(0, schedule.CartonCount - schedule.ReceivedQuantity))
            throw FactoryException.Validation("Kế hoạch mới không được nhỏ hơn lượng đã sản xuất hoặc hứa lại hàng đã nhận ở kho khác. Điều chỉnh tổng hoặc phân phối còn lại.");
        var ids = schedule.Distributions.Select(x => x.Id).ToHashSet();
        schedule.ReleasedDistributions = schedule.Distributions.Concat(schedule.ReleasedDistributions.Where(x => !ids.Contains(x.Id)).Select(x => x with { Status = "Cancelled" })).ToArray();
        schedule.Version++; schedule.PublishedVersion = schedule.Version; schedule.PublishedCartonCount = schedule.CartonCount;
        schedule.Status = "Published"; schedule.UpdatedByUserId = actor; schedule.UpdatedAt = clock.GetUtcNow();
        await source.SaveChangesAsync(ct); return schedule;
    }, ct);

    public Task<FactoryProductionSchedule> CancelScheduleAsync(Guid id, ScheduleVersionRequest request, Guid actor, CancellationToken ct) => AtomicResult(async () =>
    {
        var schedule = await VersionedScheduleAsync(id, request, ct);
        if (schedule.Status == "Cancelled") throw FactoryException.Conflict("Kế hoạch đã hủy.");
        schedule.Version++; schedule.PublishedVersion = schedule.Version;
        schedule.Status = "Cancelled"; schedule.PublishedCartonCount = 0;
        schedule.ReleasedDistributions = schedule.ReleasedDistributions.Select(x => x with { Status = "Cancelled" }).ToArray();
        schedule.UpdatedByUserId = actor; schedule.UpdatedAt = clock.GetUtcNow();
        await source.SaveChangesAsync(ct); return schedule;
    }, ct);

    private async Task<FactoryProductionSchedule> VersionedScheduleAsync(Guid id, ScheduleVersionRequest request, CancellationToken ct)
    {
        var schedule = await source.Set<FactoryProductionSchedule>().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw FactoryException.NotFound("Không tìm thấy lịch sản xuất.");
        if (schedule.Version != request.ExpectedVersion) throw FactoryException.Conflict("Lịch đã thay đổi; tải lại trước khi phát hành/hủy.");
        return schedule;
    }

    // Retain past, received and cancellation rows: disappearance never proves physical receipt.
    public async Task<ProductionSupply[]> DeliverySupplyAsync(DateOnly from, CancellationToken ct)
    {
        var plans = await source.Set<FactoryProductionSchedule>().AsNoTracking().Where(x => x.PublishedVersion > 0).ToArrayAsync(ct);
        await ScheduleActualsAsync(plans, ct);
        return plans.SelectMany(x => x.ActualDistributions).OrderBy(x => x.ReadyAtWarehouseDate).ThenBy(x => x.Id).ToArray();
    }

    private async Task<FactoryProductionSchedule[]> ScheduleActualsAsync(FactoryProductionSchedule[] plans, CancellationToken ct)
    {
        var ids = plans.Select(x => x.Id).ToArray();
        var pallets = await (from p in source.Set<FactoryPallet>().AsNoTracking()
            join b in source.Set<FactoryProductionBatch>().AsNoTracking() on p.ProductionBatchId equals b.Id
            where b.ProductionScheduleId.HasValue && ids.Contains(b.ProductionScheduleId.Value)
            select new { Pallet = p, PlanId = b.ProductionScheduleId!.Value }).ToArrayAsync(ct);
        var pids = pallets.Select(x => x.Pallet.Id).ToArray();
        var cartonCounts = await source.Set<FactoryCarton>().Where(x => pids.Contains(x.PalletId)).GroupBy(x => x.PalletId)
            .Select(x => new { Id = x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        var supplements = await source.Set<FactoryReceiptSupplement>().AsNoTracking().Where(x => pids.Contains(x.ReceivedPalletId)).ToArrayAsync(ct);
        foreach (var plan in plans)
        {
            plan.ProducedQuantity = 0; plan.DispatchedQuantity = 0; plan.ReceivedQuantity = 0;
            var receivedByWarehouse = new Dictionary<Guid, int>();
            foreach (var item in pallets.Where(x => x.PlanId == plan.Id))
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
                    physical.UnionWith(supplements.Where(x => x.ReceivedPalletId == p.Id).SelectMany(x => x.ReceivedCartonCodes));
                    physicalCount = Math.Min(cartonCount, physical.Count);
                }
                plan.ReceivedQuantity += physicalCount;
                receivedByWarehouse[warehouse] = receivedByWarehouse.GetValueOrDefault(warehouse) + physicalCount;
            }
            var result = new List<ProductionSupply>();
            // Allocate receipts deterministically across distributions without subtracting them twice.
            foreach (var row in plan.ReleasedDistributions.OrderBy(x => x.Status == "Cancelled").ThenBy(x => x.ReadyAtWarehouseDate).ThenBy(x => x.Id))
            {
                var received = Math.Min(row.Quantity, receivedByWarehouse.GetValueOrDefault(row.DestinationWarehouseId));
                receivedByWarehouse[row.DestinationWarehouseId] = receivedByWarehouse.GetValueOrDefault(row.DestinationWarehouseId) - received;
                result.Add(new(row.Id, plan.ProductId, row.DestinationWarehouseId, row.Status == "Cancelled" ? 0 : Math.Max(0, row.Quantity - received),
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
        if (produced + request.CartonCount > plan.PublishedCartonCount) throw FactoryException.Validation("Số thùng vượt tổng sản xuất đã phát hành còn lại của kế hoạch.");
        return plan.Id;
    }
}
