using System.Text.Json;
using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;

namespace Fscm.Traceability.Services;

public sealed class FactorySkuMasterService(FactoryDbContext db, IFscmGateway fscm, IConfiguration configuration, TimeProvider clock)
{
    public async Task<FscmProduct[]> FetchValidatedAsync(CancellationToken ct)
    {
        var products = await fscm.SkuMasterAsync(ct);
        foreach (var item in products)
        {
            var problem = item switch
            {
                null => "thiếu dữ liệu sản phẩm",
                { Id: var id } when id == Guid.Empty => "thiếu ID sản phẩm",
                { Sku: var sku } when string.IsNullOrWhiteSpace(sku) => "thiếu mã SKU",
                { Status: not "Published" } => "SKU chưa phát hành",
                { UpdatedAt: null } => "thiếu thời điểm cập nhật",
                { ShelfLifeHours: <= 0 } => "hạn sử dụng chuẩn phải lớn hơn 0 giờ",
                _ => null
            };
            if (problem is not null) throw InvalidSku(item?.Sku, problem);
        }
        var duplicate = products.GroupBy(item => item.Id).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
            throw InvalidSku(duplicate.First().Sku, "trùng ID sản phẩm");
        return products;
    }

    private static FactoryException InvalidSku(string? sku, string reason)
    {
        var label = string.IsNullOrWhiteSpace(sku) ? "" : $" ({sku[..Math.Min(sku.Length, 50)]})";
        return new(502, $"Danh mục FSCM có SKU không hợp lệ{label}, {reason}.");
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
                await scope.ServiceProvider.GetRequiredService<FactorySkuSyncHistory>().RunScheduledAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogWarning(error, "Không đồng bộ được danh mục SKU. Giữ bản đồng bộ gần nhất."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
