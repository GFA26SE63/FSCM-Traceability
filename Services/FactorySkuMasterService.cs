using System.Text.Json;
using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;

namespace Fscm.Traceability.Services;

public sealed class FactorySkuMasterService(FactoryDbContext db, IFscmGateway fscm, IConfiguration configuration, TimeProvider clock)
{
    public async Task SyncAsync(CancellationToken ct)
    {
        var syncedAt = clock.GetUtcNow();
        var products = await fscm.SkuMasterAsync(ct);
        if (products.Any(item => item.Id == Guid.Empty || string.IsNullOrWhiteSpace(item.Sku) || item.Status != "Published" ||
                                 item.UpdatedAt is null) || products.Select(item => item.Id).Distinct().Count() != products.Length)
            throw new FactoryException(502, "Danh mục SKU FSCM không hợp lệ.");

        var json = JsonSerializer.Serialize(products);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FACTORY_SKU_MASTER_SNAPSHOT" ("Id", "ProductsJson", "SyncedAt")
            VALUES (1, CAST({json} AS jsonb), {syncedAt})
            ON CONFLICT ("Id") DO UPDATE SET "ProductsJson" = EXCLUDED."ProductsJson", "SyncedAt" = EXCLUDED."SyncedAt"
            WHERE "FACTORY_SKU_MASTER_SNAPSHOT"."SyncedAt" <= EXCLUDED."SyncedAt"
            """, ct);
    }

    public async Task<(FscmProduct[] Products, DateTimeOffset SyncedAt)> ReadOfflineAsync(CancellationToken ct)
    {
        var snapshot = await db.Set<FactorySkuMasterSnapshot>().AsNoTracking().SingleOrDefaultAsync(row => row.Id == 1, ct);
        var maxAge = TimeSpan.FromHours(Math.Max(1, configuration.GetValue("CatalogSync:OfflineMaxAgeHours", 8)));
        if (snapshot is null || clock.GetUtcNow() - snapshot.SyncedAt >= maxAge)
            throw new FactoryException(503, "Bản danh mục SKU chưa đồng bộ hoặc đã quá hạn dùng offline. Kết nối FSCM để cập nhật.");
        return (JsonSerializer.Deserialize<FscmProduct[]>(snapshot.ProductsJson)!, snapshot.SyncedAt);
    }

    public async Task<FscmProduct[]> ProductsAsync(string token, bool offline, CancellationToken ct)
    {
        if (!offline)
        {
            try { return await fscm.ProductsAsync(token, ct); }
            catch (FactoryException error) when (error.IsFscmUnavailable) { }
        }
        return (await ReadOfflineAsync(ct)).Products;
    }

    public async Task<(FscmProduct Product, DateTimeOffset? OfflineSyncedAt)> ProductForProductionAsync(
        Guid id, string token, bool offline, CancellationToken ct)
    {
        if (!offline)
        {
            try { return (await fscm.ProductAsync(id, token, ct), null); }
            catch (FactoryException error) when (error.IsFscmUnavailable) { }
        }
        var (products, syncedAt) = await ReadOfflineAsync(ct);
        return (products.SingleOrDefault(product => product.Id == id)
            ?? throw FactoryException.Validation("SKU chưa có trong danh mục đã đồng bộ. Kết nối FSCM để cập nhật."), syncedAt);
    }
}

public sealed class FactorySkuMasterSyncWorker(IServiceScopeFactory scopes,
    ILogger<FactorySkuMasterSyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<FactorySkuSyncScheduleService>().TryClaimDueRunAsync(stoppingToken))
                    await scope.ServiceProvider.GetRequiredService<FactorySkuMasterService>().SyncAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogWarning(error, "Không đồng bộ được danh mục SKU. Giữ bản đồng bộ gần nhất."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
