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
            if (request.BatchCount is < 1 or > 9999 || request.Date == DateOnly.MinValue)
                throw FactoryException.Validation("Chọn ngày và nhập số lô từ 1 đến 9.999.");
            var start = PeriodStart(request.Period, request.Date);
            var product = await fscm.ProductAsync(request.ProductId, token, ct);
            if (product.Status != "Published") throw FactoryException.Validation("Chọn SKU đang phát hành.");
            var schedules = source.Set<FactoryProductionSchedule>();
            var schedule = await schedules.SingleOrDefaultAsync(x =>
                x.Period == request.Period && x.StartDate == start && x.ProductId == product.Id, ct);
            if (schedule is null)
            {
                var spec = await source.Set<FactorySkuPackagingSpec>().AsNoTracking()
                    .SingleOrDefaultAsync(x => x.ProductId == product.Id, ct);
                if (spec?.CartonsPerBatch is not int cartons)
                    throw FactoryException.Validation("Khai báo số thùng/lô cho SKU trước khi lên lịch.");
                schedule = new FactoryProductionSchedule
                {
                    Id = Guid.NewGuid(), Period = request.Period, StartDate = start, ProductId = product.Id,
                    Sku = product.Sku, ProductName = product.Name, CartonsPerBatch = cartons
                };
                schedules.Add(schedule);
            }
            schedule.BatchCount = request.BatchCount;
            schedule.UpdatedByUserId = actor;
            schedule.UpdatedAt = clock.GetUtcNow();
            await source.SaveChangesAsync(ct);
            return schedule;
        }, ct);

    public Task<int> DeleteScheduleAsync(Guid id, CancellationToken ct) =>
        source.Set<FactoryProductionSchedule>().Where(x => x.Id == id).ExecuteDeleteAsync(ct);
}
