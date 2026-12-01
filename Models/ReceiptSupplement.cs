namespace Fscm.Traceability.Models;

public sealed record ReceiptSupplementAcknowledgement(Guid ReceiptDocumentId, string ReceiptCode,
    Guid OriginalReceiptDocumentId, Guid OriginalPalletId, Guid ReceivedPalletId, Guid WarehouseId,
    string[] CoveredCartonCodes, string[] ReceivedCartonCodes, DateTimeOffset ReceivedAt);

public sealed class FactoryReceiptSupplement
{
    public Guid ReceiptDocumentId { get; set; }
    public string ReceiptCode { get; set; } = "";
    public Guid OriginalReceiptDocumentId { get; set; }
    public Guid OriginalPalletId { get; set; }
    public Guid ReceivedPalletId { get; set; }
    public Guid WarehouseId { get; set; }
    public string[] CoveredCartonCodes { get; set; } = [];
    public string[] ReceivedCartonCodes { get; set; } = [];
    public DateTimeOffset ReceivedAt { get; set; }
}

public sealed record ReceiptSupplementView(Guid ReceiptDocumentId, string ReceiptCode, DateTimeOffset ReceivedAt,
    Guid OriginalPalletId, string OriginalPalletCode, Guid ReceivedPalletId, string ReceivedPalletCode,
    string[] CoveredCartonCodes, string[] ReceivedCartonCodes);

public sealed record ReceiptReconciliation(int InitialMissingCount, string[] OutstandingCartonCodes,
    ReceiptSupplementView[] Supplements);
