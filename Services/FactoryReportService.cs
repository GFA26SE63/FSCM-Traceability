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

    public sealed record ReceivedPalletSnapshot(Guid PalletId, DateOnly ProductionDate, string ProductionLine,
        Guid ProductId, string Sku, string ProductName, Guid DestinationWarehouseId, string? ReceiptInspectionJson);

    public sealed record ReceivedCartonSnapshot(Guid PalletId, string Code, bool IsScheduled);

    public sealed record SamePalletSupplementSnapshot(Guid PalletId, string[] ReceivedCartonCodes);

    public async Task<ProductionActualsReport> ProductionActualsAsync(DateOnly fromDate, DateOnly toDate, CancellationToken ct)
    {
        ValidateRange(fromDate, toDate);
        var lineNames = await db.Set<FactoryProductionLine>().AsNoTracking()
            .ToDictionaryAsync(x => x.Code, x => x.Name, ct);

        var lineGroups = await (
            from c in db.Set<FactoryCarton>().AsNoTracking()
            join p in db.Set<FactoryPallet>().AsNoTracking() on c.PalletId equals p.Id
            join b in db.Set<FactoryProductionBatch>().AsNoTracking() on p.ProductionBatchId equals b.Id
            where b.ProductionDate >= fromDate && b.ProductionDate <= toDate
            group new
            {
                BatchId = b.Id,
                PalletId = p.Id,
                p.Status,
                Scheduled = b.ProductionScheduleId != null && !c.IsSupplemental
            }
            by new { b.ProductionDate, b.ProductionLine, b.ProductId, b.Sku, b.ProductName } into g
            orderby g.Key.ProductionDate, g.Key.ProductionLine, g.Key.Sku, g.Key.ProductName
            select new
            {
                g.Key.ProductionDate,
                g.Key.ProductionLine,
                g.Key.ProductId,
                g.Key.Sku,
                g.Key.ProductName,
                BatchCount = g.Select(x => x.BatchId).Distinct().LongCount(),
                PalletCount = g.Select(x => x.PalletId).Distinct().LongCount(),
                ScheduledCartons = g.Sum(x => x.Scheduled ? 1L : 0L),
                SupplementalCartons = g.Sum(x => x.Scheduled ? 0L : 1L),
                PackedCartons = g.Sum(x => x.Status == "Packed" ? 1L : 0L),
                DispatchedCartons = g.Sum(x => x.Status == "Dispatched" ? 1L : 0L),
                ReceivedCartons = g.Sum(x => x.Status == "Received" ? 1L : 0L)
            }).ToArrayAsync(ct);

        var lines = lineGroups.Select(row => new ProductionActualLineRow(
            row.ProductionDate,
            row.ProductionLine,
            lineNames.GetValueOrDefault(row.ProductionLine),
            row.ProductId,
            row.Sku,
            row.ProductName,
            row.BatchCount,
            row.PalletCount,
            row.ScheduledCartons,
            row.SupplementalCartons,
            row.PackedCartons,
            row.DispatchedCartons,
            row.ReceivedCartons)).ToArray();

        var dispatchedGroups = await (
            from c in db.Set<FactoryCarton>().AsNoTracking()
            join p in db.Set<FactoryPallet>().AsNoTracking() on c.PalletId equals p.Id
            join b in db.Set<FactoryProductionBatch>().AsNoTracking() on p.ProductionBatchId equals b.Id
            where b.ProductionDate >= fromDate && b.ProductionDate <= toDate && p.DestinationWarehouseId != null &&
                (p.Status == "Dispatched" || p.Status == "Received")
            group new { Scheduled = b.ProductionScheduleId != null && !c.IsSupplemental }
            by new
            {
                b.ProductionDate,
                b.ProductionLine,
                b.ProductId,
                b.Sku,
                b.ProductName,
                DestinationWarehouseId = p.DestinationWarehouseId!.Value
            } into g
            orderby g.Key.ProductionDate, g.Key.ProductionLine, g.Key.Sku, g.Key.DestinationWarehouseId
            select new
            {
                g.Key.ProductionDate,
                g.Key.ProductionLine,
                g.Key.ProductId,
                g.Key.Sku,
                g.Key.ProductName,
                g.Key.DestinationWarehouseId,
                DispatchedScheduledCartons = g.Sum(x => x.Scheduled ? 1L : 0L),
                DispatchedSupplementalCartons = g.Sum(x => x.Scheduled ? 0L : 1L)
            }).ToArrayAsync(ct);

        var receivedPallets = await (
            from p in db.Set<FactoryPallet>().AsNoTracking()
            join b in db.Set<FactoryProductionBatch>().AsNoTracking() on p.ProductionBatchId equals b.Id
            where b.ProductionDate >= fromDate && b.ProductionDate <= toDate &&
                p.DestinationWarehouseId != null && p.Status == "Received"
            select new ReceivedPalletSnapshot(
                p.Id, b.ProductionDate, b.ProductionLine, b.ProductId, b.Sku, b.ProductName,
                p.DestinationWarehouseId!.Value, p.ReceiptInspectionJson)).ToArrayAsync(ct);

        Dictionary<(DateOnly ProductionDate, string ProductionLine, Guid ProductId, Guid DestinationWarehouseId), (long Scheduled, long Supplemental)> receivedCounts = [];
        if (receivedPallets.Length > 0)
        {
            var palletIds = receivedPallets.Select(x => x.PalletId).ToArray();
            var cartons = await (
                from c in db.Set<FactoryCarton>().AsNoTracking()
                join p in db.Set<FactoryPallet>().AsNoTracking() on c.PalletId equals p.Id
                join b in db.Set<FactoryProductionBatch>().AsNoTracking() on p.ProductionBatchId equals b.Id
                where palletIds.Contains(c.PalletId)
                select new ReceivedCartonSnapshot(c.PalletId, c.Code, b.ProductionScheduleId != null && !c.IsSupplemental))
                .ToArrayAsync(ct);
            var supplements = await db.Set<FactoryReceiptSupplement>().AsNoTracking()
                .Where(s => palletIds.Contains(s.OriginalPalletId) && s.OriginalPalletId == s.ReceivedPalletId)
                .Select(s => new SamePalletSupplementSnapshot(s.OriginalPalletId, s.ReceivedCartonCodes))
                .ToArrayAsync(ct);
            receivedCounts = AggregateReceivedByWarehouse(receivedPallets, cartons, supplements);
        }

        var warehouseRows = dispatchedGroups.Select(row =>
        {
            var rec = receivedCounts.GetValueOrDefault((row.ProductionDate, row.ProductionLine, row.ProductId, row.DestinationWarehouseId));
            return new ProductionActualWarehouseRow(
                row.ProductionDate,
                row.ProductionLine,
                row.ProductId,
                row.Sku,
                row.ProductName,
                row.DestinationWarehouseId,
                row.DispatchedScheduledCartons,
                row.DispatchedSupplementalCartons,
                rec.Scheduled,
                rec.Supplemental);
        }).ToArray();

        return new(fromDate, toDate, lines, warehouseRows);
    }

    public static Dictionary<(DateOnly ProductionDate, string ProductionLine, Guid ProductId, Guid DestinationWarehouseId), (long Scheduled, long Supplemental)>
        AggregateReceivedByWarehouse(
            IEnumerable<ReceivedPalletSnapshot> pallets,
            IEnumerable<ReceivedCartonSnapshot> cartons,
            IEnumerable<SamePalletSupplementSnapshot> samePalletSupplements)
    {
        var cartonsByPallet = cartons.ToLookup(x => x.PalletId);
        var supplementsByPallet = samePalletSupplements.ToLookup(x => x.PalletId);
        var result = new Dictionary<(DateOnly, string, Guid, Guid), (long Scheduled, long Supplemental)>();
        foreach (var pallet in pallets)
        {
            HashSet<string>? accepted = null;
            if (!string.IsNullOrWhiteSpace(pallet.ReceiptInspectionJson))
            {
                accepted = ReceiptInspection.Read(pallet.ReceiptInspectionJson)
                    .Where(x => x.Disposition != "Missing")
                    .Select(x => x.CartonCode)
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var s in supplementsByPallet[pallet.PalletId])
                    accepted.UnionWith(s.ReceivedCartonCodes);
            }

            long scheduled = 0, supplemental = 0;
            foreach (var carton in cartonsByPallet[pallet.PalletId])
            {
                if (accepted is not null && !accepted.Contains(carton.Code)) continue;
                if (carton.IsScheduled) scheduled++;
                else supplemental++;
            }

            var key = (pallet.ProductionDate, pallet.ProductionLine, pallet.ProductId, pallet.DestinationWarehouseId);
            var existing = result.GetValueOrDefault(key);
            result[key] = (existing.Scheduled + scheduled, existing.Supplemental + supplemental);
        }
        return result;
    }

    public static void ValidateRange(DateOnly from, DateOnly to)
    {
        if (from == DateOnly.MinValue || to == DateOnly.MaxValue || from > to || to.DayNumber - from.DayNumber >= 366)
            throw FactoryException.Validation("Chọn khoảng ngày hợp lệ, tối đa 366 ngày.");
    }
}
