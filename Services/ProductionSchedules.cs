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

    public Task<FactoryProductionSchedule[]> SchedulesAsync(string period, DateOnly date, CancellationToken ct)
    {
        var start = PeriodStart(period, date);
        return source.Set<FactoryProductionSchedule>().AsNoTracking()
            .Where(x => x.Period == period && x.StartDate == start).OrderBy(x => x.Sku).ToArrayAsync(ct);
    }

    public Task<FactoryProductionSchedule[]> ScheduleCalendarAsync(DateOnly month, CancellationToken ct)
    {
        var first = PeriodStart("month", month);
        var last = new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
        var firstWeek = PeriodStart("week", first);
        var firstYear = PeriodStart("year", first);
        return source.Set<FactoryProductionSchedule>().AsNoTracking()
            .Where(x => x.Period == "day" && x.StartDate >= first && x.StartDate <= last
                || x.Period == "week" && x.StartDate >= firstWeek && x.StartDate <= last
                || x.Period == "month" && x.StartDate == first
                || x.Period == "year" && x.StartDate == firstYear)
            .OrderBy(x => x.StartDate).ThenBy(x => x.Period).ThenBy(x => x.Sku).ToArrayAsync(ct);
    }

    public Task<FactoryProductionSchedule> SaveScheduleAsync(SaveProductionSchedule request, Guid actor, string token, CancellationToken ct) =>
        AtomicResult(async () =>
        {
            if (request.CartonCount is < 1 or > 9999 || request.Date == DateOnly.MinValue)
                throw FactoryException.Validation("Chọn ngày và nhập số thùng dự kiến từ 1 đến 9.999.");
            var start = PeriodStart(request.Period, request.Date);
            if (request.DestinationWarehouseId.HasValue != request.ReadyAtWarehouseDate.HasValue || request.ReadyAtWarehouseDate < start)
                throw FactoryException.Validation("Chọn cả kho đích và ngày sẵn sàng tại kho, không trước ngày sản xuất.");
            if (request.DestinationWarehouseId is { } warehouseId)
                _ = await fscm.WarehouseAsync(warehouseId, token, ct);
            var product = await fscm.ProductAsync(request.ProductId, token, ct);
            if (product.Status != "Published") throw FactoryException.Validation("Chọn SKU đang phát hành.");
            var schedules = source.Set<FactoryProductionSchedule>();
            var schedule = await schedules.SingleOrDefaultAsync(x =>
                x.Period == request.Period && x.StartDate == start && x.ProductId == product.Id, ct);
            if (schedule is null)
            {
                var spec = await source.Set<FactorySkuPackagingSpec>().AsNoTracking()
                    .SingleOrDefaultAsync(x => x.ProductId == product.Id, ct);
                if (spec is null)
                    throw FactoryException.Validation("Khai báo số sản phẩm/carton cho SKU trước khi lên lịch.");
                schedule = new FactoryProductionSchedule
                {
                    Id = Guid.NewGuid(), Period = request.Period, StartDate = start, ProductId = product.Id,
                    Sku = product.Sku, ProductName = product.Name
                };
                schedules.Add(schedule);
            }
            schedule.CartonCount = request.CartonCount;
            schedule.DestinationWarehouseId = request.DestinationWarehouseId;
            schedule.ReadyAtWarehouseDate = request.ReadyAtWarehouseDate;
            schedule.UpdatedByUserId = actor;
            schedule.UpdatedAt = clock.GetUtcNow();
            await source.SaveChangesAsync(ct);
            return schedule;
        }, ct);

    public async Task<object[]> DeliverySupplyAsync(DateOnly from, CancellationToken ct) =>
        (await source.Set<FactoryProductionSchedule>().AsNoTracking()
            .Where(x => x.Period == "day" && x.DestinationWarehouseId != null && x.ReadyAtWarehouseDate >= from)
            .OrderBy(x => x.ReadyAtWarehouseDate).ToArrayAsync(ct))
        .Select(x => (object)new { x.Id, x.ProductId, DestinationWarehouseId = x.DestinationWarehouseId!.Value,
            Quantity = x.CartonCount, ReadyAtWarehouseDate = x.ReadyAtWarehouseDate!.Value }).ToArray();

    public Task<int> DeleteScheduleAsync(Guid id, CancellationToken ct) =>
        source.Set<FactoryProductionSchedule>().Where(x => x.Id == id).ExecuteDeleteAsync(ct);
}
