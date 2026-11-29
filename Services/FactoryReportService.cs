using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;

namespace Fscm.Traceability.Services;

public sealed record DispatchReportRow(DateOnly DispatchDate, Guid WarehouseId, long PalletCount, long CartonCount, long UnitCount);
public sealed record DispatchReportWarehouse(Guid Id, string? Name);
public sealed record DispatchReport(DispatchReportWarehouse[] Warehouses, DispatchReportRow[] Rows);
public sealed record ProductionReportRow(DateOnly ProductionDate, string ProductionLine, string Sku, string ProductName,
    long BatchCount, long PalletCount, long CartonCount, long UnitCount);

public sealed class FactoryReportService(FactoryDbContext db)
{
    public async Task<DispatchReport> DispatchesAsync(DateOnly from, DateOnly to, Guid? warehouseId, CancellationToken ct)
    {
        ValidateRange(from, to);
        var offset = TimeSpan.FromHours(7);
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), offset).ToUniversalTime();
        var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), offset).ToUniversalTime();
        var dispatched = db.Set<FactoryPallet>().AsNoTracking().Where(p => p.DestinationWarehouseId.HasValue &&
            p.DispatchedAt.HasValue && (p.Status == "Dispatched" || p.Status == "Received"));
        var notes = db.Set<FactoryDispatchNote>().AsNoTracking();

        // Include historical warehouses even when the selected period is empty or a warehouse was deactivated.
        var warehouses = await dispatched.Select(p => p.DestinationWarehouseId!.Value).Distinct()
            .Select(id => new DispatchReportWarehouse(id, notes.Where(n => n.DestinationWarehouseId == id && n.DestinationWarehouseName != "")
                .OrderByDescending(n => n.DispatchedAt).ThenBy(n => n.Id).Select(n => n.DestinationWarehouseName).FirstOrDefault()))
            .ToArrayAsync(ct);
        var inPeriod = dispatched.Where(p => p.DispatchedAt >= start && p.DispatchedAt < end);
        if (warehouseId.HasValue)
            inPeriod = inPeriod.Where(p => p.DestinationWarehouseId == warehouseId);

        // Both dispatch paths stamp the pallet. Aggregate first by dispatch instant so all pallets
        // of the same dispatch collapse in SQL, then roll up by the Vietnam business date.
        var shipments = await (from p in inPeriod
            join b in db.Set<FactoryProductionBatch>().AsNoTracking() on p.ProductionBatchId equals b.Id
            let cartons = db.Set<FactoryCarton>().LongCount(c => c.PalletId == p.Id)
            group new { Cartons = cartons, Units = cartons * b.UnitsPerCarton }
                by new { Warehouse = p.DestinationWarehouseId!.Value, At = p.DispatchedAt!.Value } into g
            select new { g.Key.Warehouse, g.Key.At, Pallets = g.LongCount(), Cartons = g.Sum(p => p.Cartons), Units = g.Sum(p => p.Units) })
            .ToArrayAsync(ct);
        var rows = shipments.GroupBy(s => (Date: ProductionService.VietnamDate(s.At), s.Warehouse))
            .OrderByDescending(g => g.Key.Date).ThenBy(g => g.Key.Warehouse)
            .Select(g => new DispatchReportRow(g.Key.Date, g.Key.Warehouse, g.Sum(s => s.Pallets), g.Sum(s => s.Cartons), g.Sum(s => s.Units)))
            .ToArray();
        return new(warehouses, rows);
    }

    public async Task<ProductionReportRow[]> ProductionAsync(DateOnly from, DateOnly to, string? line, CancellationToken ct)
    {
        ValidateRange(from, to);
        line = line?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(line) && line is not ("A" or "B" or "C" or "D"))
            throw FactoryException.Validation("Line sản xuất phải là A, B, C hoặc D.");

        var batches = db.Set<FactoryProductionBatch>().AsNoTracking().Where(b => b.ProductionDate >= from && b.ProductionDate <= to);
        if (!string.IsNullOrEmpty(line))
            batches = batches.Where(b => b.ProductionLine == line);

        return await (from b in batches
            join p in db.Set<FactoryPallet>().AsNoTracking() on b.Id equals p.ProductionBatchId
            let cartons = db.Set<FactoryCarton>().LongCount(c => c.PalletId == p.Id)
            group new { BatchId = b.Id, Cartons = cartons, Units = cartons * b.UnitsPerCarton }
                by new { b.ProductionDate, b.ProductionLine, b.Sku, b.ProductName } into g
            orderby g.Key.ProductionDate descending, g.Key.ProductionLine, g.Key.Sku, g.Key.ProductName
            select new ProductionReportRow(g.Key.ProductionDate, g.Key.ProductionLine, g.Key.Sku, g.Key.ProductName,
                g.Select(p => p.BatchId).Distinct().LongCount(), g.LongCount(), g.Sum(p => p.Cartons), g.Sum(p => p.Units)))
            .ToArrayAsync(ct);
    }

    private static void ValidateRange(DateOnly from, DateOnly to)
    {
        if (from == DateOnly.MinValue || to == DateOnly.MaxValue || from > to || to.DayNumber - from.DayNumber >= 366)
            throw FactoryException.Validation("Chọn khoảng ngày hợp lệ, tối đa 366 ngày.");
    }
}
