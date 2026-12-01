using Fscm.Traceability.Models;

namespace Fscm.Traceability.Services;

public sealed partial class ProductionService
{
    private async Task EnsureProductionNotHeldAsync(Guid[] batchIds, CancellationToken ct)
    {
        foreach (var group in batchIds.Chunk(100))
        {
            if ((await fscm.HeldProductionIdsAsync(group, ct)).Length > 0)
                throw FactoryException.Conflict("Phiếu xuất có lô đang bị giữ để thu hồi trong FSCM.");
        }
    }
}
