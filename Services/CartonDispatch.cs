using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;

namespace Fscm.Traceability.Services;

public sealed partial class ProductionService
{
    public Task<ReadyCartonBatch[]> ReadyCartonsAsync(CancellationToken ct)
    {
        var today = VietnamDate(clock.GetUtcNow());
        return (from carton in source.Set<FactoryCarton>().AsNoTracking()
                join groupRow in source.Set<FactoryPallet>().AsNoTracking() on carton.PalletId equals groupRow.Id
                join batch in source.Set<FactoryProductionBatch>().AsNoTracking() on groupRow.ProductionBatchId equals batch.Id
                where groupRow.Status == "Packed" && batch.ProductionDate <= today && batch.ExpirationDate >= today
                group carton by new { batch.Id, batch.Code, batch.Sku, batch.ProductName, batch.ProductionDate, batch.ExpirationDate } into batches
                orderby batches.Key.ExpirationDate, batches.Key.Code
                select new ReadyCartonBatch(batches.Key.Id, batches.Key.Code, batches.Key.Sku, batches.Key.ProductName,
                    batches.Key.ProductionDate, batches.Key.ExpirationDate, batches.Count())
                {
                    SupplementalCartonCount = batches.Count(c => c.IsSupplemental)
                }).ToArrayAsync(ct);
    }

    private async Task<FactoryPallet[]> PrepareCartonDispatchLinesAsync(CartonDispatchLine[] lines, bool preferSupplemental, CancellationToken ct)
    {
        if (lines.Length is < 1 or > 100 || lines.Any(x => x is null || x.BatchId == Guid.Empty || x.CartonCount is < 1 or > 9999)
            || lines.Select(x => x.BatchId).Distinct().Count() != lines.Length)
            throw FactoryException.Validation("Nhập số thùng nguyên dương cho từng lô khác nhau, tối đa 100 dòng.");

        var today = VietnamDate(clock.GetUtcNow());
        var groups = new List<FactoryPallet>(lines.Length);
        foreach (var line in lines.OrderBy(x => x.BatchId))
        {
            var cartons = await (from carton in source.Set<FactoryCarton>()
                                 join packed in source.Set<FactoryPallet>() on carton.PalletId equals packed.Id
                                 join batch in source.Set<FactoryProductionBatch>() on packed.ProductionBatchId equals batch.Id
                                 where packed.Status == "Packed" && batch.Id == line.BatchId
                                     && batch.ProductionDate <= today && batch.ExpirationDate >= today
                                 // Phiếu bù lấy thùng bổ sung trước. Phiếu thường ưu tiên phần theo lịch.
                                 orderby (carton.IsSupplemental == preferSupplemental) descending, carton.Sequence, carton.Code
                                 select carton).Take(line.CartonCount).ToArrayAsync(ct);
            if (cartons.Length != line.CartonCount)
                throw FactoryException.Conflict("Số thùng sẵn sàng của lô không đủ. Tải lại danh sách và kiểm tra số lượng.");

            // The existing manifest and acknowledgement contract stores one group per dispatch line.
            // Only the carton codes represent physical labels in this workflow.
            var id = Guid.NewGuid();
            var group = new FactoryPallet { Id = id, ProductionBatchId = line.BatchId, Code = $"CDL-{id:N}" };
            source.Add(group);
            groups.Add(group);
            foreach (var carton in cartons) carton.PalletId = id;
        }
        await source.SaveChangesAsync(ct);
        return groups.ToArray();
    }
}
