using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;

namespace Fscm.Traceability.Services;

public sealed partial class ProductionService
{
    public Task<Guid> AcknowledgeReceiptSupplementAsync(ReceiptSupplementAcknowledgement request, CancellationToken ct) =>
        Atomic(async () =>
        {
            var code = request.ReceiptCode?.Trim();
            var covered = SupplementCartonCodes(request.CoveredCartonCodes);
            var received = SupplementCartonCodes(request.ReceivedCartonCodes);
            if (string.IsNullOrEmpty(code) || code.Length > 100 || request.ReceiptDocumentId == Guid.Empty ||
                request.OriginalReceiptDocumentId == Guid.Empty || request.ReceiptDocumentId == request.OriginalReceiptDocumentId ||
                request.OriginalPalletId == Guid.Empty || request.ReceivedPalletId == Guid.Empty || request.WarehouseId == Guid.Empty ||
                request.ReceivedAt == default || covered.Length != received.Length ||
                (request.OriginalPalletId == request.ReceivedPalletId && !covered.SequenceEqual(received)))
                throw FactoryException.Validation("Phiếu nhận bổ sung hoặc danh sách carton không hợp lệ.");

            // PostgreSQL stores microseconds; compare replay timestamps at the persisted precision.
            var receivedAt = new DateTimeOffset(request.ReceivedAt.UtcTicks - request.ReceivedAt.UtcTicks % 10, TimeSpan.Zero);
            var supplements = source.Set<FactoryReceiptSupplement>();
            var existing = await supplements.FindAsync([request.ReceiptDocumentId], ct);
            if (existing is not null)
            {
                if (existing.ReceiptCode != code || existing.OriginalReceiptDocumentId != request.OriginalReceiptDocumentId ||
                    existing.OriginalPalletId != request.OriginalPalletId || existing.ReceivedPalletId != request.ReceivedPalletId ||
                    existing.WarehouseId != request.WarehouseId || existing.ReceivedAt != receivedAt ||
                    !existing.CoveredCartonCodes.SequenceEqual(covered) || !existing.ReceivedCartonCodes.SequenceEqual(received))
                    throw FactoryException.Conflict("Phiếu nhận bổ sung đã được xác nhận với nội dung khác.");
                return existing.ReceiptDocumentId;
            }

            var pallets = await (from pallet in source.Set<FactoryPallet>().AsNoTracking()
                join batch in source.Set<FactoryProductionBatch>().AsNoTracking() on pallet.ProductionBatchId equals batch.Id
                where pallet.Id == request.OriginalPalletId || pallet.Id == request.ReceivedPalletId
                select new { Pallet = pallet, batch.ProductId }).ToDictionaryAsync(row => row.Pallet.Id, ct);
            if (!pallets.TryGetValue(request.OriginalPalletId, out var original) ||
                !pallets.TryGetValue(request.ReceivedPalletId, out var actual))
                throw FactoryException.NotFound("Không tìm thấy pallet của phiếu nhận bổ sung.");
            if (original.Pallet.ReceiptDocumentId != request.OriginalReceiptDocumentId ||
                original.Pallet.DestinationWarehouseId != request.WarehouseId ||
                actual.Pallet.DestinationWarehouseId != request.WarehouseId || original.ProductId != actual.ProductId ||
                original.Pallet.Status != "Received" || actual.Pallet.Status != "Received")
                throw FactoryException.Conflict("Pallet chưa xác nhận kiểm đếm hoặc không khớp phiếu nhập gốc, kho hay sản phẩm.");

            var originalInspection = ReceiptInspection.Read(original.Pallet.ReceiptInspectionJson ?? "[]");
            var actualInspection = ReceiptInspection.Read(actual.Pallet.ReceiptInspectionJson ?? "[]");
            // FSCM validates the quarantine decision before sending a linked supplement.
            var replaceable = originalInspection.Where(row => row.Disposition == "Missing" ||
                (request.OriginalPalletId != request.ReceivedPalletId && row.Disposition == "Damaged"))
                .Select(row => row.CartonCode).ToHashSet();
            var receivable = actualInspection.Where(row => row.Disposition == "Missing" ||
                    (actual.Pallet.ReceiptDocumentId == request.ReceiptDocumentId && row.Disposition == "Accepted"))
                .Select(row => row.CartonCode).ToHashSet();
            if (!replaceable.IsSupersetOf(covered) || !receivable.IsSupersetOf(received))
                throw FactoryException.Conflict("Carton không khớp biên bản kiểm đếm của pallet nhập gốc hoặc pallet nhận thực tế.");

            var related = await supplements.AsNoTracking().Where(row => row.OriginalPalletId == request.OriginalPalletId ||
                row.ReceivedPalletId == request.OriginalPalletId || row.ReceivedPalletId == request.ReceivedPalletId ||
                row.OriginalPalletId == request.ReceivedPalletId).ToArrayAsync(ct);
            if (ResolvedCartons(related, request.OriginalPalletId).Overlaps(covered) ||
                ResolvedCartons(related, request.ReceivedPalletId).Overlaps(received))
                throw FactoryException.Conflict("Carton đã được xác nhận ở một phiếu nhận bổ sung khác.");

            supplements.Add(new FactoryReceiptSupplement
            {
                ReceiptDocumentId = request.ReceiptDocumentId, ReceiptCode = code, OriginalReceiptDocumentId = request.OriginalReceiptDocumentId,
                OriginalPalletId = request.OriginalPalletId, ReceivedPalletId = request.ReceivedPalletId, WarehouseId = request.WarehouseId,
                CoveredCartonCodes = covered, ReceivedCartonCodes = received, ReceivedAt = receivedAt
            });
            await source.SaveChangesAsync(ct);
            return request.ReceiptDocumentId;
        }, ct);

    private static string[] SupplementCartonCodes(string[]? codes)
    {
        if (codes is not { Length: > 0 and <= 100 } || codes.Any(code => string.IsNullOrWhiteSpace(code) || code.Length > 120))
            throw FactoryException.Validation("Mỗi lượt nhận bổ sung phải có từ 1 đến 100 mã carton hợp lệ.");
        var normalized = codes.Select(code => code.Trim()).Order(StringComparer.Ordinal).ToArray();
        if (normalized.Distinct(StringComparer.Ordinal).Count() != normalized.Length)
            throw FactoryException.Validation("Mã carton nhận bổ sung bị trùng.");
        return normalized;
    }

    private static HashSet<string> ResolvedCartons(IEnumerable<FactoryReceiptSupplement> rows, Guid palletId) =>
        rows.SelectMany(row => (row.OriginalPalletId == palletId ? row.CoveredCartonCodes : [])
            .Concat(row.ReceivedPalletId == palletId ? row.ReceivedCartonCodes : [])).ToHashSet(StringComparer.Ordinal);

    private async Task<Dictionary<Guid, ReceiptReconciliation>> ReceiptReconciliationsAsync(FactoryPallet[] pallets, CancellationToken ct)
    {
        var ids = pallets.Where(pallet => pallet.ReceiptInspectionJson != null).Select(pallet => pallet.Id).ToArray();
        if (ids.Length == 0) return [];
        var history = await (from supplement in source.Set<FactoryReceiptSupplement>().AsNoTracking()
            join original in source.Set<FactoryPallet>().AsNoTracking() on supplement.OriginalPalletId equals original.Id
            join received in source.Set<FactoryPallet>().AsNoTracking() on supplement.ReceivedPalletId equals received.Id
            where ids.Contains(supplement.OriginalPalletId) || ids.Contains(supplement.ReceivedPalletId)
            orderby supplement.ReceivedAt, supplement.ReceiptDocumentId
            select new { Supplement = supplement, OriginalPalletCode = original.Code, ReceivedPalletCode = received.Code }).ToArrayAsync(ct);
        var reports = new Dictionary<Guid, ReceiptReconciliation>();
        foreach (var pallet in pallets.Where(row => row.ReceiptInspectionJson != null))
        {
            var related = history.Where(row => row.Supplement.OriginalPalletId == pallet.Id || row.Supplement.ReceivedPalletId == pallet.Id).ToArray();
            var missing = ReceiptInspection.Read(pallet.ReceiptInspectionJson!).Where(row => row.Disposition == "Missing")
                .Select(row => row.CartonCode).ToArray();
            var resolved = ResolvedCartons(related.Select(row => row.Supplement), pallet.Id);
            reports[pallet.Id] = new(missing.Length, missing.Where(code => !resolved.Contains(code)).Order(StringComparer.Ordinal).ToArray(),
                related.Select(row => new ReceiptSupplementView(row.Supplement.ReceiptDocumentId, row.Supplement.ReceiptCode,
                    row.Supplement.ReceivedAt, row.Supplement.OriginalPalletId, row.OriginalPalletCode, row.Supplement.ReceivedPalletId,
                    row.ReceivedPalletCode, row.Supplement.CoveredCartonCodes, row.Supplement.ReceivedCartonCodes)).ToArray());
        }
        return reports;
    }
}
