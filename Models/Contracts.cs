using System.Text.Json.Serialization;

namespace Fscm.Traceability.Models;

/// <remarks>The dispatch-note fields were added later (nullable) so FSCM can group pallets of one PXN into one PNK.</remarks>
public sealed record DispatchedPallet(Guid PalletId, string PalletCode, Guid DestinationWarehouseId,
    DateTimeOffset? DispatchedAt, string BatchCode, string Sku, string ProductName, int CartonCount, DateOnly ExpirationDate,
    Guid? DispatchNoteId = null, string? DispatchCode = null, string? VehicleNumber = null, string? DriverName = null);

/// <summary>Dispatch note (PXN) a pallet left the factory on; null for pallets dispatched before dispatch notes existed.</summary>
public sealed record PalletDispatchInfo(Guid PalletId, Guid? DispatchNoteId, string? DispatchCode);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SimulateProductionRequest(string FactoryCode, string ProductionLine, Guid ProductId,
    DateOnly ProductionDate, DateOnly ExpirationDate, int CartonCount, Guid? ProductionScheduleId = null,
    // Bỏ qua các trường mới khi vắng mặt để giữ nguyên hash của yêu cầu cũ.
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SupplementalCartonCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SupplementReason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SupplementReference = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExpectedPublishedVersion = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpsertPackagingSpecRequest(Guid ProductId, int UnitsPerCarton);
public sealed record SetLineSkusRequest(string ProductionLine, Guid[] ProductIds);
public sealed record SaveProductionLineRequest(string Code, string Name);
public sealed record VerifyFactoryPasswordRequest(string CurrentPassword);
public sealed record ChangeFactoryPasswordRequest(string CurrentPassword, string NewPassword, string ConfirmPassword);
public sealed record ProductionStandardsResponse(FactorySkuPackagingSpec[] PackagingSpecs, FactoryLineSkuRule[] LineRules, FactoryProductionLine[] Lines);
public sealed record FactoryBatchPage(FactoryBatchView[] Items, int Page, int PageSize, int TotalCount, string[] Lines);
public sealed record FactoryBatchView(FactoryProductionBatch Batch, string Sku, string ProductName, FactoryPallet[] Pallets, int CartonCount, int UnitCount);
public sealed record PalletManifest(FactoryPallet Pallet, FactoryProductionBatch Batch, string Sku, string ProductName, FactoryCarton[] Cartons,
    FactoryReplacementSource? Replacement = null);
public sealed record FactoryReplacementSource(Guid OriginalDispatchId, Guid OriginalPalletId, Guid OriginalReceiptId, string DispatchCode);
public sealed record FactoryReplacementLine(string Code, string BatchCode, int CartonCount);
public sealed record FactoryReplacementDispatch(Guid Id, string Code, Guid OriginalPalletId, int CartonCount, string[] PalletCodes,
    FactoryReplacementLine[]? Lines = null);
public sealed record WarehouseReplacementReceipt(Guid ReceiptId, string ReceiptCode, string PalletCode, string[] ReceivedCodes, int? ClosedDispatchCartonCount = null);
public sealed record WarehouseShortage(string PalletCode, string[] MissingCartonCodes, WarehouseReplacementReceipt[] Supplements,
    string ReceiptCode, string ReceiptStatus, string[]? ReplacementCartonCodes = null, string[]? OutstandingReplacementCartonCodes = null);
public sealed record FactoryReplacementProgress(Guid OriginalPalletId, string PalletCode, Guid ReceiptId, string ReceiptCode,
    int InitialShortage, int Dispatched, int Received, int Outstanding, int AvailableToDispatch,
    FactoryReplacementDispatch[] Dispatches, WarehouseReplacementReceipt[] Receipts);
public sealed record FactoryReplacementOverview(Guid OriginalDispatchId, string OriginalDispatchCode, FactoryReplacementProgress[] Pallets);
public sealed record SourceTrace(FactoryProductionBatch Batch, string Sku, FactoryPallet? Pallet, FactoryCarton? Carton,
    FactoryProductUnit? Unit, FactoryProductUnit[] Units, string[] CartonCodes, Guid[] DestinationWarehouseIds);
public sealed record ReceiptAcknowledgement(Guid PalletId, Guid ReceiptDocumentId, Guid WarehouseId, DateTimeOffset ReceivedAt, string? ReceiptInspectionJson = null);
public sealed record FscmUser(Guid Id, string Email, string FullName, string Role);
public sealed record FscmSession(string AccessToken, DateTimeOffset AccessTokenExpiresAt, string RefreshToken, DateTimeOffset RefreshTokenExpiresAt, FscmUser User);
public sealed record FscmProduct(Guid Id, string Sku, string Name, string Status, int ShelfLifeHours = 0, DateTimeOffset? UpdatedAt = null);
public sealed record FscmWarehouse(Guid Id, string Code, string Name, bool IsActive);
/// <summary>Yêu cầu sản xuất bù đã duyệt tại FSCM; Quantity tính theo thùng.</summary>
public sealed record FactoryReplenishment(Guid Id, string Code, string Source, Guid? ClaimId, string? OrderCode, string Sku,
    string ProductName, Guid WarehouseId, string WarehouseCode, decimal Quantity, string Status, string? Reason,
    string? Note, string? ReviewNote, string? FactoryBatchCode, DateTimeOffset CreatedAt, DateTimeOffset? ReviewedAt, int Version);
public sealed record CompleteReplenishment(string FactoryBatchCode);
public sealed record ProductPage(FscmProduct[] Items, int TotalCount, int Page, int PageSize);
public sealed record LoginRequest(string Identifier, string Password);
/// <summary>Dispatch from the batch dialog. Vehicle and driver are required, the same as a dispatch note (PXN).</summary>
public sealed record DispatchRequest(Guid DestinationWarehouseId, Guid[]? PalletIds = null,
    Guid? VehicleId = null, Guid? DriverId = null, string? Note = null);
public sealed record PalletOverview(FactoryPallet Pallet, int CartonCount, int UnitCount,
    ReceiptReconciliation? ReceiptReconciliation = null);
public sealed record BatchDetail(FactoryProductionBatch Batch, string Sku, string ProductName,
    PalletOverview[] Pallets, int CartonCount, int UnitCount);
public sealed record MappingRow
{
    public bool IsSupplemental { get; init; }
    public string BatchCode { get; init; } = "";
    public string PalletCode { get; init; } = "";
    public string CartonCode { get; init; } = "";
    public string Sku { get; init; } = "";
    public string? UnitCode { get; init; }
    public int UnitsInCarton { get; init; }
    public DateOnly ProductionDate { get; init; }
    public DateOnly ExpirationDate { get; init; }
}
public sealed record MappingPage(MappingRow[] Items, int Page, int PageSize, int TotalCount);
/// <summary>Everything printed on a whole-batch QR sheet: the batch, its pallets and (optionally) their cartons.</summary>
public sealed record BatchLabelSheet(FactoryProductionBatch Batch, string Sku, BatchLabelPallet[] Pallets, bool IncludeCartons);
public sealed record BatchLabelPallet(FactoryPallet Pallet, int CartonCount, FactoryCarton[] Cartons);

public sealed record ReadyPalletView(
    Guid PalletId,
    string PalletCode,
    Guid BatchId,
    string BatchCode,
    string Sku,
    string ProductName,
    string ProductionLine,
    DateOnly ProductionDate,
    DateOnly ExpirationDate,
    int CartonCount,
    int UnitCount
);

public sealed record CartonDispatchLine(Guid BatchId, int CartonCount);
public sealed record ReadyCartonBatch(Guid BatchId, string BatchCode, string Sku, string ProductName,
    DateOnly ProductionDate, DateOnly ExpirationDate, int CartonCount)
{
    public int SupplementalCartonCount { get; init; }
}
public sealed record PublishedSchedule(DateOnly[] Months, PublishedScheduleLine[] Lines,
    Dictionary<DateOnly, DateOnly[]>? PartialMonths = null)
{
    // A covered day can have zero cartons. Absence of a partial entry means the
    // entire month is authoritative, including feeds from older FSCM deployments.
    internal HashSet<DateOnly> CoveredDays()
    {
        static FactoryException Invalid() => new(502, "Phạm vi lịch sản xuất từ FSCM không hợp lệ.");
        if (Months is null || Lines is null || Months.Any(m => m.Day != 1) ||
            Months.Distinct().Count() != Months.Length || PartialMonths?.Keys.Except(Months).Any() == true)
            throw Invalid();

        var covered = new HashSet<DateOnly>();
        foreach (var month in Months)
        {
            if (PartialMonths?.TryGetValue(month, out var days) == true)
            {
                if (days is not { Length: > 0 }) throw Invalid();
                foreach (var date in days)
                    if (date.Year != month.Year || date.Month != month.Month || !covered.Add(date))
                        throw Invalid();
            }
            else
            {
                var length = DateTime.DaysInMonth(month.Year, month.Month);
                for (var day = 0; day < length; day++) covered.Add(month.AddDays(day));
            }
        }
        if (Lines.Any(x => x is null || !covered.Contains(x.Date))) throw Invalid();
        return covered;
    }
}
public sealed record PublishedScheduleLine(DateOnly Date, Guid ProductId, string Sku, string ProductName,
    Guid WarehouseId, string WarehouseCode, string WarehouseName, int CartonCount, Guid ScheduleId, Guid DistributionId,
    DateOnly PlannedDispatchDate, DateOnly ReadyAtWarehouseDate);
public sealed record ScheduledDestination(Guid WarehouseId, string WarehouseCode, string WarehouseName, long CartonCount,
    long ReceivedQuantity, DateOnly? PlannedDispatchDate, DateOnly? ReadyAtWarehouseDate);
public sealed record ScheduleBucketDestination(Guid WarehouseId, long CartonCount);
public sealed record ScheduleBucket(DateOnly From, DateOnly To, long CartonCount, ScheduleBucketDestination[] Destinations);
public sealed record ScheduledProduct(Guid ProductId, string Sku, string ProductName, int? UnitsPerCarton,
    long CartonCount, long ProducedQuantity, long DispatchedQuantity, long ReceivedQuantity, ScheduledDestination[] Warehouses)
{
    public Guid? ProductionScheduleId { get; init; }
    public int? PublishedVersion { get; init; }
    public long SupplementalQuantity { get; init; }
    public long RemainingQuantity { get; init; }
    public ScheduleBucket[] Buckets { get; init; } = [];
}
public sealed record ScheduledDay(DateOnly Date, int SkuCount, long CartonCount);
public sealed record ProductionSchedule(DateOnly From, DateOnly To, long CartonCount, ScheduledDay[] Days, ScheduledProduct[] Products);
public sealed record ProductionDistribution(Guid Id, Guid DestinationWarehouseId, int Quantity, DateOnly PlannedDispatchDate, DateOnly ReadyAtWarehouseDate, string Status = "Published");
public sealed record ProductionSupply(Guid Id, Guid ProductId, Guid DestinationWarehouseId, int Quantity, DateOnly ReadyAtWarehouseDate, Guid PlanId, int Version, string Status, int PlannedQuantity, int ReceivedQuantity)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? ProductionDate { get; init; }
}

public sealed record CreateDispatchNoteRequest(
    Guid DestinationWarehouseId,
    Guid[]? PalletIds = null,
    Guid? VehicleId = null,
    Guid? DriverId = null,
    string? Note = null,
    Guid? OriginalDispatchId = null,
    Guid? OriginalPalletId = null,
    PackReplacementPallet? Split = null,
    CartonDispatchLine[]? CartonLines = null,
    Guid? OriginalLineId = null,
    Guid? RequestId = null
);

public sealed record PackReplacementPallet(Guid RequestId, string SourcePalletCode, string[] CartonCodes);

public sealed record FactoryDispatchNoteSummary(
    Guid Id,
    string Code,
    string FactoryCode,
    Guid DestinationWarehouseId,
    string DestinationWarehouseName,
    string? VehicleNumber,
    string? DriverName,
    string? Note,
    int PalletCount,
    int CartonCount,
    int UnitCount,
    DateTimeOffset DispatchedAt,
    string CreatedByName,
    string Status,
    string[] PalletCodes
);

public sealed record FactoryDispatchNotePage(FactoryDispatchNoteSummary[] Items, int Page, int PageSize, int TotalCount);

public sealed record FactoryDispatchPalletItem(
    Guid PalletId,
    string PalletCode,
    string BatchCode,
    string Sku,
    string ProductName,
    DateOnly ProductionDate,
    DateOnly ExpirationDate,
    int CartonCount,
    int UnitCount,
    string Status,
    DateTimeOffset? ReceivedAt,
    string? ReceiptInspectionJson,
    ReceiptReconciliation? ReceiptReconciliation = null
);

public sealed record FactoryDispatchNoteDetail(
    FactoryDispatchNote Note,
    FactoryDispatchPalletItem[] Pallets,
    string Status
);

public sealed record ProductionActualLineRow(
    DateOnly ProductionDate,
    string ProductionLine,
    string? ProductionLineName,
    Guid ProductId,
    string Sku,
    string ProductName,
    long BatchCount,
    long PalletCount,
    long ScheduledCartons,
    long SupplementalCartons,
    long PackedCartons,
    long DispatchedCartons,
    long ReceivedCartons
);

public sealed record ProductionActualWarehouseRow(
    DateOnly ProductionDate,
    string ProductionLine,
    Guid ProductId,
    string Sku,
    string ProductName,
    Guid DestinationWarehouseId,
    long DispatchedScheduledCartons,
    long DispatchedSupplementalCartons,
    long ReceivedScheduledCartons,
    long ReceivedSupplementalCartons
);

public sealed record ProductionActualsReport(
    DateOnly FromDate,
    DateOnly ToDate,
    ProductionActualLineRow[] Lines,
    ProductionActualWarehouseRow[] Warehouses
);

public sealed class FactoryException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
    public int? CurrentShelfLifeHours { get; init; }
    public bool IsFscmUnavailable { get; init; }
    public static FactoryException FscmUnavailable() =>
        new(503, "Chưa kết nối được FSCM. Thử lại khi kết nối được khôi phục.") { IsFscmUnavailable = true };
    public static FactoryException Validation(string message) => new(400, message);
    public static FactoryException NotFound(string message) => new(404, message);
    public static FactoryException Conflict(string message) => new(409, message);
}
