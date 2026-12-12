using System.Text.Json;
using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;

namespace Fscm.Traceability.Services;

public sealed partial class ProductionService
{
    public async Task<FactoryReplacementDispatch[]> ReplacementDispatchesAsync(Guid receiptId, CancellationToken ct)
    {
        var notes = await source.Set<FactoryDispatchNote>().AsNoTracking().Where(x => x.OriginalReceiptId == receiptId)
            .OrderBy(x => x.DispatchedAt).ThenBy(x => x.Code).ToArrayAsync(ct);
        var ids = notes.Select(note => note.Id).ToArray();
        var lines = await (from row in source.Set<FactoryPallet>().AsNoTracking()
                           join batch in source.Set<FactoryProductionBatch>().AsNoTracking() on row.ProductionBatchId equals batch.Id
                           where row.DispatchNoteId.HasValue && ids.Contains(row.DispatchNoteId.Value) && row.Code.StartsWith("CDL-")
                           select new { DispatchId = row.DispatchNoteId!.Value, Line = new FactoryReplacementLine(row.Code, batch.Code,
                               source.Set<FactoryCarton>().Count(carton => carton.PalletId == row.Id)) }).ToArrayAsync(ct);
        var byNote = lines.ToLookup(row => row.DispatchId, row => row.Line);
        return notes.Select(note => ToReplacementDispatch(note) with { Lines = byNote[note.Id].ToArray() }).ToArray();
    }

    public async Task<FactoryReplacementOverview> ReplacementOverviewAsync(Guid dispatchId, string token, CancellationToken ct)
    {
        var note = await source.Set<FactoryDispatchNote>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == dispatchId, ct)
            ?? throw FactoryException.NotFound("Không tìm thấy phiếu xuất xưởng.");
        if (note.OriginalDispatchId is Guid originalId)
            note = await source.Set<FactoryDispatchNote>().AsNoTracking().SingleAsync(x => x.Id == originalId, ct);
        var pallets = await source.Set<FactoryPallet>().AsNoTracking()
            .Where(x => x.DispatchNoteId == note.Id && x.ReceiptDocumentId != null && x.ReceiptInspectionJson != null)
            .OrderBy(x => x.Code).ToArrayAsync(ct);
        var shortages = pallets.Where(pallet => CountPotentialReplacement(pallet) > 0);
        var progress = new List<FactoryReplacementProgress>();
        foreach (var receipt in shortages.GroupBy(x => x.ReceiptDocumentId!.Value))
        {
            var reports = await fscm.ReceiptShortagesAsync(receipt.Key, token, ct);
            var dispatches = await ReplacementDispatchesAsync(receipt.Key, ct);
            foreach (var pallet in receipt)
            {
                var report = reports.SingleOrDefault(x => x.PalletCode == pallet.Code);
                var initial = report?.ReplacementCartonCodes?.Length ?? CountMissing(pallet);
                if (report is not null && initial > 0)
                    progress.Add(Progress(pallet, report, initial, dispatches.Where(x => x.OriginalPalletId == pallet.Id).ToArray()));
            }
        }
        return new(note.Id, note.Code, progress.ToArray());
    }

    private async Task<(Guid OriginalDispatchId, Guid OriginalPalletId, Guid OriginalReceiptId)?> ValidateReplacementAsync(CreateDispatchNoteRequest request,
        IEnumerable<FactoryProductionBatch> batches, int cartons, string token, CancellationToken ct)
    {
        var originalLineId = request.OriginalLineId ?? request.OriginalPalletId;
        if (request.OriginalDispatchId is null && originalLineId is null) return null;
        if (request.OriginalDispatchId is not Guid dispatchId || originalLineId is not Guid palletId)
            throw FactoryException.Validation("Chọn phiếu xuất gốc và dòng hàng bị thiếu.");
        var pallet = await source.Set<FactoryPallet>().AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == palletId && x.DispatchNoteId == dispatchId, ct);
        if (pallet?.ReceiptDocumentId is not Guid receiptId || pallet.DestinationWarehouseId != request.DestinationWarehouseId ||
            CountPotentialReplacement(pallet) == 0)
            throw FactoryException.Conflict("Pallet gốc chưa có ghi nhận thiếu hoặc hỏng từ kho nhận.");
        if (await source.Set<FactoryDispatchNote>().AnyAsync(x => x.Id == dispatchId && x.OriginalDispatchId != null, ct))
            throw FactoryException.Conflict("Hãy lập xuất bù từ phiếu xuất gốc.");
        var batch = await source.Set<FactoryProductionBatch>().AsNoTracking().SingleAsync(x => x.Id == pallet.ProductionBatchId, ct);
        var today = VietnamDate(clock.GetUtcNow());
        if (batches.Any(x => x.ProductId != batch.ProductId || x.FactoryCode != batch.FactoryCode ||
                            x.UnitsPerCarton != batch.UnitsPerCarton || x.ProductionDate > today || x.ExpirationDate < today))
            throw FactoryException.Conflict("Pallet bù phải cùng nhà máy, sản phẩm, quy cách thùng và còn hạn.");

        var report = (await fscm.ReceiptShortagesAsync(receiptId, token, ct)).SingleOrDefault(x => x.PalletCode == pallet.Code);
        if (report?.ReceiptStatus != "Posted")
            throw FactoryException.Conflict("Kho cần ghi sổ phiếu nhập gốc trước khi xuất bù.");
        var dispatches = (await ReplacementDispatchesAsync(receiptId, ct)).Where(x => x.OriginalPalletId == pallet.Id).ToArray();
        var progress = Progress(pallet, report, report.ReplacementCartonCodes?.Length ?? CountMissing(pallet), dispatches);
        if (cartons == 0 || cartons > progress.AvailableToDispatch)
            throw FactoryException.Conflict($"Pallet gốc chỉ còn {progress.AvailableToDispatch} thùng có thể xuất bù sau khi tính hàng đang giao.");
        return (dispatchId, palletId, receiptId);
    }

    private static int CountMissing(FactoryPallet pallet) => ReceiptInspection.Read(pallet.ReceiptInspectionJson ?? "[]")
        .Count(x => x.Disposition == "Missing");

    private static int CountPotentialReplacement(FactoryPallet pallet) => ReceiptInspection.Read(pallet.ReceiptInspectionJson ?? "[]")
        .Count(x => x.Disposition is "Missing" or "Damaged");

    private static FactoryReplacementDispatch ToReplacementDispatch(FactoryDispatchNote note) =>
        new(note.Id, note.Code, note.OriginalPalletId!.Value, note.CartonCount, JsonSerializer.Deserialize<string[]>(note.PalletCodesJson)!);

    private static FactoryReplacementProgress Progress(FactoryPallet pallet, WarehouseShortage report, int initial,
        FactoryReplacementDispatch[] dispatches)
    {
        var dispatched = dispatches.Sum(x => x.CartonCount);
        var replacementPalletCodes = dispatches.SelectMany(x => x.PalletCodes).ToHashSet();
        var accounted = report.Supplements.Where(x => replacementPalletCodes.Contains(x.PalletCode))
            .GroupBy(x => x.PalletCode).Sum(group => group.Max(x => x.ClosedDispatchCartonCount) ?? group.Sum(x => x.ReceivedCodes.Length));
        var outstanding = (report.OutstandingReplacementCartonCodes ?? report.MissingCartonCodes).Length;
        var available = report.ReceiptStatus == "Posted" ? Math.Max(0, outstanding - Math.Max(0, dispatched - accounted)) : 0;
        return new(pallet.Id, pallet.Code, pallet.ReceiptDocumentId!.Value, report.ReceiptCode, initial, dispatched,
            initial - outstanding, outstanding, available, dispatches, report.Supplements);
    }
}
