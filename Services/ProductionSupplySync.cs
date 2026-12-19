using System.Security.Cryptography;
using System.Text.Json;
using Fscm.Traceability.Models;

namespace Fscm.Traceability.Services;

public sealed record ProductionSupplyCursor(DateOnly From, byte[] Hashes, bool IncludeProductionDate = false);
public sealed record ProductionSupplyChanges(byte[] Digest, Dictionary<int, ProductionSupply[]> Replacements);

public static class ProductionSupplySync
{
    // Roll older weeks into the same slots so the cursor is always at most 4 KiB before Base64.
    // A slot covers complete weeks including cancellations, receipts and older commitments.
    private const int Slots = 128;
    private const int Size = SHA256.HashSizeInBytes;

    public static async Task<ProductionSupplyChanges> ChangesAsync(ProductionSupplyCursor cursor,
        ProductionService service, CancellationToken ct)
    {
        if (cursor.From == default || cursor.Hashes is not { Length: 0 or Slots * Size })
            throw FactoryException.Validation("Phiên bản nguồn sản xuất không hợp lệ.");
        var rows = await service.DeliverySupplyAsync(cursor.From, ct);
        // Older consumers also verify the hash of every field they deserialize.
        return Compare(cursor.IncludeProductionDate ? rows : rows.Select(x => x with { ProductionDate = null }).ToArray(),
            cursor.Hashes);
    }

    public static ProductionSupplyChanges Compare(ProductionSupply[] supply, byte[] previous)
    {
        var weeks = supply.ToLookup(row => row.ReadyAtWarehouseDate.DayNumber / 7 % Slots);
        var hashes = new byte[Slots * Size];
        var replacements = new Dictionary<int, ProductionSupply[]>();
        for (int slot = 0; slot < Slots; slot++)
        {
            var rows = weeks[slot].OrderBy(x => x.ReadyAtWarehouseDate).ThenBy(x => x.Id).ToArray();
            var hash = hashes.AsSpan(slot * Size, Size);
            // Hash the wire values, not just PublishedVersion. Receipts change available quantities
            // without publishing a new schedule. An empty slot's all-zero hash acts as a tombstone.
            if (rows.Length != 0) SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rows, JsonSerializerOptions.Web), hash);
            if (previous.Length == 0 ? rows.Length != 0 : !hash.SequenceEqual(previous.AsSpan(slot * Size, Size)))
                replacements.Add(slot, rows);
        }
        return new(SHA256.HashData(hashes), replacements);
    }
}
