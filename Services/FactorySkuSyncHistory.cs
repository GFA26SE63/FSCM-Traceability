using System.Text.Json;
using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;

namespace Fscm.Traceability.Services;

public sealed record SkuSyncRunPage(FactorySkuSyncRun[] Items, int Page, int PageSize, int Total);

public sealed class FactorySkuSyncHistory(FactoryDbContext db, FactorySkuSyncScheduleService schedule,
    FactorySkuMasterService master, TimeProvider clock, IHostApplicationLifetime lifetime, ILogger<FactorySkuSyncHistory> logger)
{
    private const int PageSize = 10;
    private IOrderedQueryable<FactorySkuSyncRun> LatestRuns => db.Set<FactorySkuSyncRun>().AsNoTracking()
        .OrderByDescending(run => run.StartedAt).ThenByDescending(run => run.Id);

    public async Task<SkuSyncRunPage> PageAsync(int page, CancellationToken ct)
    {
        var total = await LatestRuns.CountAsync(ct);
        page = Math.Clamp(page, 1, Math.Max(1, (total - 1) / PageSize + 1));
        var items = await LatestRuns.Skip((page - 1) * PageSize).Take(PageSize).ToArrayAsync(ct);
        return new(items, page, PageSize, total);
    }

    public async Task RunScheduledAsync(CancellationToken ct)
    {
        var expiredAt = clock.GetUtcNow().AddMinutes(-2);
        await db.Set<FactorySkuSyncRun>().Where(run => run.Status == "Running" && run.StartedAt < expiredAt)
            .ExecuteUpdateAsync(update => update
                .SetProperty(run => run.FinishedAt, run => run.StartedAt.AddMinutes(2))
                .SetProperty(run => run.Status, "Failed")
                .SetProperty(run => run.Error, "Lượt đồng bộ bị gián đoạn trước khi ghi được kết quả."), ct);
        if (await TryStartAsync(null, ct) is { } runId)
            await CompleteAsync(runId);
    }

    public async Task<FactorySkuSyncRun> RetryAsync(Guid failedRunId, CancellationToken ct)
    {
        var original = await LatestRuns.SingleOrDefaultAsync(run => run.Id == failedRunId, ct)
            ?? throw FactoryException.NotFound("Không tìm thấy lượt đồng bộ SKU.");
        if (original.Status != "Failed")
            throw FactoryException.Conflict("Chỉ có thể đồng bộ lại từ một lượt đã thất bại.");
        var runId = await TryStartAsync(failedRunId, ct)
            ?? throw FactoryException.Conflict("Đang có lượt đồng bộ SKU chạy. Thử lại sau khi lượt đó hoàn tất.");
        return await CompleteAsync(runId);
    }

    private async Task<Guid?> TryStartAsync(Guid? retryOfId, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        return await db.Database.CreateExecutionStrategy().ExecuteAsync<Guid?>(async () =>
        {
            if (await LatestRuns.AnyAsync(run => run.Id == id, ct)) return id;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // A busy run rolls back the scheduled claim so the next tick can try the same slot.
            if (retryOfId is null && !await schedule.TryClaimDueRunAsync(ct)) return null;
            var startedAt = clock.GetUtcNow();
            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FACTORY_SKU_SYNC_RUN" ("Id", "RetryOfId", "StartedAt", "Status")
                VALUES ({id}, {retryOfId}, {startedAt}, 'Running')
                ON CONFLICT DO NOTHING
                """, ct) == 0) return null;
            await transaction.CommitAsync(ct);
            return id;
        });
    }

    private async Task<FactorySkuSyncRun> CompleteAsync(Guid id)
    {
        // Once recorded, complete the attempt independently of a browser disconnect.
        using var fetchTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        fetchTimeout.CancelAfter(TimeSpan.FromSeconds(60));
        using var recordTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        try
        {
            var products = await master.FetchValidatedAsync(fetchTimeout.Token);
            var json = JsonSerializer.Serialize(products);
            var finishedAt = clock.GetUtcNow();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                WITH completed AS (
                    UPDATE "FACTORY_SKU_SYNC_RUN"
                    SET "Status" = 'Succeeded', "FinishedAt" = {finishedAt}, "SkuCount" = {products.Length}
                    WHERE "Id" = {id} AND "Status" = 'Running'
                    RETURNING "StartedAt"
                )
                INSERT INTO "FACTORY_SKU_MASTER_SNAPSHOT" ("Id", "ProductsJson", "SyncedAt")
                SELECT 1, CAST({json} AS jsonb), "StartedAt" FROM completed
                ON CONFLICT ("Id") DO UPDATE SET "ProductsJson" = EXCLUDED."ProductsJson", "SyncedAt" = EXCLUDED."SyncedAt"
                WHERE "FACTORY_SKU_MASTER_SNAPSHOT"."SyncedAt" <= EXCLUDED."SyncedAt"
                """, recordTimeout.Token);
        }
        catch (Exception error)
        {
            var message = error switch
            {
                FactoryException { Status: 401 or 403 } denied =>
                    $"FSCM từ chối khóa đồng bộ (HTTP {denied.Status}). Kiểm tra cấu hình tích hợp ở hai hệ thống.",
                FactoryException { IsFscmUnavailable: true } =>
                    "Không kết nối được FSCM hoặc FSCM phản hồi quá thời gian chờ. Kiểm tra dịch vụ FSCM.",
                FactoryException known => known.Message,
                JsonException => "FSCM trả dữ liệu SKU sai định dạng. Kiểm tra API danh mục SKU.",
                OperationCanceledException when lifetime.ApplicationStopping.IsCancellationRequested =>
                    "Lượt đồng bộ bị gián đoạn vì Traceability đang dừng.",
                OperationCanceledException when fetchTimeout.IsCancellationRequested =>
                    "Lượt đồng bộ SKU vượt quá thời gian chờ.",
                _ => "Traceability không hoàn tất được lượt đồng bộ. Kiểm tra nhật ký dịch vụ theo mã lượt."
            };
            if (error is FactoryException or JsonException or OperationCanceledException)
                logger.LogWarning("Đồng bộ SKU {RunId} thất bại ({ErrorType}). {Message}", id, error.GetType().Name, message);
            else
                logger.LogWarning(error, "Traceability không hoàn tất được lượt đồng bộ SKU {RunId}.", id);
            using var failureTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await db.Set<FactorySkuSyncRun>().Where(run => run.Id == id && run.Status == "Running")
                .ExecuteUpdateAsync(update => update.SetProperty(run => run.FinishedAt, clock.GetUtcNow())
                    .SetProperty(run => run.Status, "Failed").SetProperty(run => run.Error, message), failureTimeout.Token);
        }
        using var readTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return await LatestRuns.SingleAsync(run => run.Id == id, readTimeout.Token);
    }
}
