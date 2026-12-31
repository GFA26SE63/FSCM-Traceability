using ReceiptInspection = Fscm.Traceability.Models.ReceiptInspection;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Fscm.Traceability.Services;

public sealed partial class ProductionService(FactoryDbContext source, IFscmGateway fscm, TimeProvider clock, FactorySkuMasterService skuMaster)
{
    public static string BatchCode(string factory, DateOnly date, string line, int sequence) => $"BID-{factory}-{date:yyyyMMdd}-{line}-{sequence:D4}";
    public static string DispatchNoteCode(string factory, DateOnly date, int sequence) => $"PXN-{factory}-{date:yyyyMMdd}-{sequence:D4}";
    public static string StockCode(string warehouse, string sku, string batch, DateOnly received, DateOnly expiry) =>
        $"{warehouse}-{sku}-{batch}-{received:yyyyMMdd}-{expiry:yyyyMMdd}";
    public static DateOnly VietnamDate(DateTimeOffset instant) => DateOnly.FromDateTime(instant.ToOffset(TimeSpan.FromHours(7)).DateTime);
    public static void Validate(SimulateProductionRequest data, DateOnly today)
    {
        if (!Regex.IsMatch(data.FactoryCode ?? "", "^[A-Z0-9]{1,12}$") || !IsLineCode(data.ProductionLine))
            throw FactoryException.Validation("Mã nhà máy gồm 1–12 chữ in hoa/số; mã line là một chữ cái in hoa.");
        if (data.ProductionDate == default || data.ProductionDate > today)
            throw FactoryException.Validation("Nhập ngày sản xuất hợp lệ, không ở tương lai.");
        if (data.CartonCount is < 1 or > 9999)
            throw FactoryException.Validation("Nhập số thùng của lô từ 1 đến 9.999.");
        var extra = data.SupplementalCartonCount ?? 0;
        if (extra < 0 || extra > data.CartonCount)
            throw FactoryException.Validation("Số thùng bổ sung phải nằm trong tổng số thùng của lô.");
        if (extra == 0 && (data.SupplementReason is not null || !string.IsNullOrWhiteSpace(data.SupplementReference)))
            throw FactoryException.Validation("Chỉ ghi lý do và tham chiếu khi có thùng bổ sung.");
        if (extra > 0 && data.SupplementReason is not ("replacement" or "reserve"))
            throw FactoryException.Validation("Chọn lý do bổ sung để bù hàng thiếu, hỏng hoặc dự phòng.");
        if (data.SupplementReference is { } reference &&
            (reference.Length > 120 || reference.Any(c => c is '<' or '>' || char.IsControl(c))))
            throw FactoryException.Validation("Tham chiếu tối đa 120 ký tự văn bản, không chứa thẻ hoặc ký tự điều khiển.");
    }

    public async Task<FactoryBatchView[]> ListAsync(CancellationToken ct)
    {
        var batches = await source.Set<FactoryProductionBatch>().AsNoTracking().OrderByDescending(x => x.CreatedAt).Take(100).ToArrayAsync(ct);
        return await BatchViewsAsync(batches, ct);
    }

    public static void ValidateBatchPage(int page, int pageSize)
    {
        if (page is < 1 or > 1000000 || pageSize is < 1 or > 100)
            throw FactoryException.Validation("Trang từ 1; tối đa 100 dòng/trang.");
    }

    public IQueryable<FactoryProductionBatch> BatchListQuery(string? search, string? line)
    {
        var query = source.Set<FactoryProductionBatch>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(line)) query = query.Where(x => x.ProductionLine == line.Trim());
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToUpperInvariant();
            query = query.Where(x => x.Code.ToUpper().Contains(term) || x.Sku.ToUpper().Contains(term) || x.ProductName.ToUpper().Contains(term));
        }
        return query;
    }

    public async Task<FactoryBatchPage> ListPageAsync(int page, int pageSize, string? search, string? line, bool oldestFirst, CancellationToken ct)
    {
        ValidateBatchPage(page, pageSize);
        var query = BatchListQuery(search, line);
        var total = await query.CountAsync(ct);
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)));
        var ordered = oldestFirst
            ? query.OrderBy(x => x.ProductionDate).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id)
            : query.OrderByDescending(x => x.ProductionDate).ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id);
        var batches = await ordered.Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        var lines = await source.Set<FactoryProductionBatch>().AsNoTracking().Select(x => x.ProductionLine).Distinct().OrderBy(x => x).ToArrayAsync(ct);
        return new(await BatchViewsAsync(batches, ct), page, pageSize, total, lines);
    }

    private async Task<FactoryBatchView[]> BatchViewsAsync(FactoryProductionBatch[] batches, CancellationToken ct)
    {
        var ids = batches.Select(x => x.Id).ToArray();
        var pallets = await source.Set<FactoryPallet>().AsNoTracking().Where(x => ids.Contains(x.ProductionBatchId)).ToArrayAsync(ct);
        var palletIds = pallets.Select(x => x.Id).ToArray();
        var counts = await source.Set<FactoryCarton>().Where(x => palletIds.Contains(x.PalletId)).GroupBy(x => x.PalletId)
            .Select(x => new { Id = x.Key, Count = x.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        return batches.Select(b => {
            var ps = pallets.Where(p => p.ProductionBatchId == b.Id).OrderBy(p => p.Code).ToArray();
            var count = ps.Sum(p => counts.GetValueOrDefault(p.Id));
            return new FactoryBatchView(b, b.Sku, b.ProductName, ps, count, count * b.UnitsPerCarton);
        }).ToArray();
    }

    public async Task<BatchDetail> DetailAsync(Guid id, CancellationToken ct)
    {
        var batch = await source.Set<FactoryProductionBatch>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw FactoryException.NotFound("Không tìm thấy lô sản xuất.");
        var pallets = await source.Set<FactoryPallet>().AsNoTracking().Where(x => x.ProductionBatchId == id).OrderBy(x => x.Code).ToArrayAsync(ct);
        var palletIds = pallets.Select(p => p.Id).ToArray();
        var cartonCounts = await source.Set<FactoryCarton>().Where(c => palletIds.Contains(c.PalletId)).GroupBy(c => c.PalletId)
            .Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        var unitCounts = await (from u in source.Set<FactoryProductUnit>()
            join c in source.Set<FactoryCarton>() on u.CartonId equals c.Id
            where palletIds.Contains(c.PalletId)
            group u by c.PalletId into g select new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        var reconciliation = await ReceiptReconciliationsAsync(pallets, ct);
        return new(batch, batch.Sku, batch.ProductName,
            pallets.Select(p => new PalletOverview(p, cartonCounts.GetValueOrDefault(p.Id), unitCounts.GetValueOrDefault(p.Id),
                reconciliation.GetValueOrDefault(p.Id))).ToArray(),
            cartonCounts.Values.Sum(), unitCounts.Values.Sum());
    }

    /// <summary>Read-only data for the whole-batch QR sheet (codes as issued at creation).</summary>
    public async Task<BatchLabelSheet> BatchLabelsAsync(Guid id, bool includeCartons, CancellationToken ct)
    {
        var batch = await source.Set<FactoryProductionBatch>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw FactoryException.NotFound("Không tìm thấy lô sản xuất.");
        var pallets = await source.Set<FactoryPallet>().AsNoTracking().Where(x => x.ProductionBatchId == id).OrderBy(x => x.Code).ToArrayAsync(ct);
        var palletIds = pallets.Select(p => p.Id).ToArray();
        var cartons = await source.Set<FactoryCarton>().AsNoTracking().Where(c => palletIds.Contains(c.PalletId))
            .OrderBy(c => c.Sequence).ToArrayAsync(ct);
        var byPallet = cartons.GroupBy(c => c.PalletId).ToDictionary(g => g.Key, g => g.ToArray());
        return new(batch, batch.Sku, pallets.Select(p => {
            var own = byPallet.GetValueOrDefault(p.Id) ?? [];
            return new BatchLabelPallet(p, own.Length, includeCartons ? own : []);
        }).ToArray(), includeCartons);
    }

    public static void ValidateMappingPage(string level, int page, int pageSize)
    {
        if (level is not ("cartons" or "units") || page is < 1 or > 1000000 || pageSize is < 1 or > 200)
            throw FactoryException.Validation("Cấp xem là cartons/units; trang từ 1; tối đa 200 dòng/trang.");
    }

    // One row per carton or one row per serialized unit, preserving every parent identifier.
    public IQueryable<MappingRow> MappingQuery(Guid id, string level, string? pallet, string? carton, string? search)
    {
        var cartons = from c in source.Set<FactoryCarton>().AsNoTracking()
            join p in source.Set<FactoryPallet>().AsNoTracking() on c.PalletId equals p.Id
            join b in source.Set<FactoryProductionBatch>().AsNoTracking() on p.ProductionBatchId equals b.Id
            where b.Id == id && (pallet == null || p.Code == pallet) && (carton == null || c.Code == carton)
            select new { c.Id, c.IsSupplemental, CartonCode = c.Code, PalletCode = p.Code, BatchCode = b.Code, b.Sku, b.ProductionDate, b.ExpirationDate };
        var term = search?.Trim().ToUpperInvariant();
        if (level == "cartons")
        {
            // A serial (UID) search finds the carton that holds it.
            if (!string.IsNullOrEmpty(term)) cartons = cartons.Where(c => c.CartonCode.ToUpper().Contains(term) || c.PalletCode.ToUpper().Contains(term) || c.Sku.ToUpper().Contains(term)
                || source.Set<FactoryProductUnit>().Any(u => u.CartonId == c.Id && u.Code.ToUpper().Contains(term)));
            return cartons.Select(c => new MappingRow { IsSupplemental = c.IsSupplemental, BatchCode = c.BatchCode, PalletCode = c.PalletCode, CartonCode = c.CartonCode, Sku = c.Sku,
                UnitsInCarton = source.Set<FactoryProductUnit>().Count(u => u.CartonId == c.Id), ProductionDate = c.ProductionDate, ExpirationDate = c.ExpirationDate });
        }
        var units = from c in cartons join u in source.Set<FactoryProductUnit>().AsNoTracking() on c.Id equals u.CartonId
            select new { c.IsSupplemental, c.BatchCode, c.PalletCode, c.CartonCode, c.Sku, UnitCode = u.Code, c.ProductionDate, c.ExpirationDate, CartonId = c.Id };
        if (!string.IsNullOrEmpty(term)) units = units.Where(u => u.UnitCode.ToUpper().Contains(term) || u.CartonCode.ToUpper().Contains(term) || u.PalletCode.ToUpper().Contains(term) || u.Sku.ToUpper().Contains(term));
        return units.Select(u => new MappingRow { IsSupplemental = u.IsSupplemental, BatchCode = u.BatchCode, PalletCode = u.PalletCode, CartonCode = u.CartonCode, Sku = u.Sku, UnitCode = u.UnitCode,
            UnitsInCarton = source.Set<FactoryProductUnit>().Count(x => x.CartonId == u.CartonId), ProductionDate = u.ProductionDate, ExpirationDate = u.ExpirationDate });
    }

    public async Task<MappingPage> MappingAsync(Guid id, string level, string? pallet, string? carton, string? search, int page, int pageSize, CancellationToken ct)
    {
        ValidateMappingPage(level, page, pageSize);
        if (!await source.Set<FactoryProductionBatch>().AnyAsync(x => x.Id == id, ct)) throw FactoryException.NotFound("Không tìm thấy lô sản xuất.");
        var rows = MappingQuery(id, level, pallet, carton, search);
        var count = await rows.CountAsync(ct);
        var ordered = rows.OrderBy(x => x.PalletCode).ThenBy(x => x.CartonCode);
        if (level == "units") ordered = ordered.ThenBy(x => x.UnitCode);
        var items = await ordered.Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        return new(items, page, pageSize, count);
    }

    public async Task<ProductionStandardsResponse> GetStandardsAsync(CancellationToken ct)
    {
        var specs = await source.Set<FactorySkuPackagingSpec>().AsNoTracking().OrderBy(x => x.Sku).ToArrayAsync(ct);
        var rules = await source.Set<FactoryLineSkuRule>().AsNoTracking().OrderBy(x => x.ProductionLine).ThenBy(x => x.Sku).ToArrayAsync(ct);
        var lines = await source.Set<FactoryProductionLine>().AsNoTracking().OrderBy(x => x.Code).ToArrayAsync(ct);
        return new(specs, rules, lines);
    }

    public async Task<FactorySkuPackagingSpec> UpsertPackagingSpecAsync(UpsertPackagingSpecRequest request, Guid actor, string accessToken, CancellationToken ct)
    {
        if (request.UnitsPerCarton is < 1 or > 1000)
            throw FactoryException.Validation("Quy chuẩn đóng gói: 1–1.000 sản phẩm/carton.");
        var product = await fscm.ProductAsync(request.ProductId, accessToken, ct);
        if (product.Status != "Published")
            throw FactoryException.Validation("Chỉ cấu hình quy chuẩn cho SKU đang phát hành.");
        var now = clock.GetUtcNow();
        var existing = await source.Set<FactorySkuPackagingSpec>().SingleOrDefaultAsync(x => x.ProductId == request.ProductId, ct);
        if (existing is null)
        {
            existing = new FactorySkuPackagingSpec
            {
                ProductId = product.Id,
                Sku = product.Sku,
                ProductName = product.Name,
                UnitsPerCarton = request.UnitsPerCarton,
                UpdatedByUserId = actor,
                UpdatedAt = now
            };
            source.Add(existing);
        }
        else
        {
            existing.Sku = product.Sku;
            existing.ProductName = product.Name;
            existing.UnitsPerCarton = request.UnitsPerCarton;
            existing.UpdatedByUserId = actor;
            existing.UpdatedAt = now;
        }
        await source.SaveChangesAsync(ct);
        return existing;
    }

    public async Task DeletePackagingSpecAsync(Guid productId, CancellationToken ct)
    {
        var existing = await source.Set<FactorySkuPackagingSpec>().SingleOrDefaultAsync(x => x.ProductId == productId, ct);
        if (existing is not null)
        {
            source.Remove(existing);
            await source.SaveChangesAsync(ct);
        }
    }

    public async Task<FactoryLineSkuRule[]> SetLineSkusAsync(SetLineSkusRequest request, Guid actor, string accessToken, CancellationToken ct)
    {
        if (!IsLineCode(request.ProductionLine))
            throw FactoryException.Validation("Mã line phải là một chữ cái từ A đến Z.");
        var productIds = (request.ProductIds ?? []).Distinct().ToArray();
        var products = await fscm.ProductsAsync(accessToken, ct);
        var byId = products.Where(p => p.Status == "Published").ToDictionary(p => p.Id);
        foreach (var id in productIds)
            if (!byId.ContainsKey(id))
                throw FactoryException.Validation("Chỉ được gán SKU đang phát hành cho line.");
        var now = clock.GetUtcNow();
        return await AtomicResult(async () =>
        {
            await RequireLineAsync(request.ProductionLine, ct);
            var current = await source.Set<FactoryLineSkuRule>().Where(x => x.ProductionLine == request.ProductionLine).ToArrayAsync(ct);
            source.RemoveRange(current);
            var next = productIds.Select(id =>
            {
                var p = byId[id];
                return new FactoryLineSkuRule
                {
                    Id = Guid.NewGuid(),
                    ProductionLine = request.ProductionLine,
                    ProductId = p.Id,
                    Sku = p.Sku,
                    ProductName = p.Name,
                    CreatedByUserId = actor,
                    CreatedAt = now
                };
            }).OrderBy(x => x.Sku).ToArray();
            source.AddRange(next);
            await source.SaveChangesAsync(ct);
            return next;
        }, ct);
    }

    public async Task<Guid> SimulateAsync(SimulateProductionRequest data, string key, Guid actor, string accessToken, CancellationToken ct, bool offline = false)
    {
        var today = VietnamDate(clock.GetUtcNow());
        Validate(data, today);
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100) throw FactoryException.Validation("Idempotency-Key cần 1–100 ký tự.");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { actor, data }))));
        return await Atomic(async () => {
            var previous = await source.Set<FactoryProductionBatch>().SingleOrDefaultAsync(x => x.OperationKey == key, ct);
            if (previous is not null)
            {
                if (previous.RequestHash != hash) throw FactoryException.Conflict("Khóa thao tác đã dùng cho nội dung khác.");
                return previous.Id;
            }
            await RequireLineAsync(data.ProductionLine, ct);
            var (product, offlineSyncedAt) = await skuMaster.ProductForProductionAsync(data.ProductId, accessToken, offline, ct);
            if (product.Status != "Published") throw FactoryException.Validation("Chọn SKU đang phát hành.");
            if (product.ShelfLifeHours <= 0)
                throw new FactoryException(400, $"SKU {product.Sku} chưa có thời hạn sử dụng chuẩn trong FSCM.")
                { CurrentShelfLifeHours = product.ShelfLifeHours };
            if (product.ShelfLifeHours % 24 != 0)
                throw new FactoryException(400, $"SKU {product.Sku} cần giờ sản xuất để tính HSD. Form hiện lưu ngày sản xuất.")
                { CurrentShelfLifeHours = product.ShelfLifeHours };
            var shelfLifeDays = product.ShelfLifeHours / 24;
            if (shelfLifeDays > DateOnly.MaxValue.DayNumber - data.ProductionDate.DayNumber)
                throw new FactoryException(400, $"Thời hạn sử dụng chuẩn của SKU {product.Sku} vượt phạm vi ngày hợp lệ.")
                { CurrentShelfLifeHours = product.ShelfLifeHours };
            var expirationDate = data.ProductionDate.AddDays(shelfLifeDays);
            if (expirationDate < today)
                throw new FactoryException(400, "Lô đã hết hạn theo ngày sản xuất và thời hạn chuẩn mới nhất của SKU.")
                { CurrentShelfLifeHours = product.ShelfLifeHours };
            if (data.ExpirationDate != expirationDate)
                throw new FactoryException(409, $"HSD theo dữ liệu FSCM là {expirationDate:dd/MM/yyyy}. Kiểm tra HSD và bấm tạo lô lại.")
                {
                    CurrentShelfLifeHours = product.ShelfLifeHours
                };
            if (await source.Set<FactoryLineSkuRule>().AnyAsync(x => x.ProductionLine == data.ProductionLine, ct) &&
                !await source.Set<FactoryLineSkuRule>().AnyAsync(x => x.ProductionLine == data.ProductionLine && x.ProductId == data.ProductId, ct))
                throw FactoryException.Validation($"SKU {product.Sku} không thuộc danh sách được phép sản xuất trên Line {data.ProductionLine}.");
            var spec = await source.Set<FactorySkuPackagingSpec>().AsNoTracking().SingleOrDefaultAsync(x => x.ProductId == data.ProductId, ct)
                ?? throw FactoryException.Validation($"SKU {product.Sku} chưa có quy chuẩn đóng gói. Khai báo quy chuẩn trong Cấu hình Master Data trước khi sản xuất.");
            var quantity = data.CartonCount;
            if (quantity > 9999 || (long)quantity * spec.UnitsPerCarton > 50000)
                throw FactoryException.Validation("Một lô tối đa 9.999 thùng và 50.000 sản phẩm.");
            // Serializable isolation + unique key protects a daily sequence across all four lines.
            var sequence = (await source.Set<FactoryProductionBatch>().Where(x => x.FactoryCode == data.FactoryCode && x.ProductionDate == data.ProductionDate)
                .MaxAsync(x => (int?)x.DailySequence, ct) ?? 0) + 1;
            if (sequence > 9999) throw FactoryException.Conflict("Đã hết dải 4 số cho ngày sản xuất này.");
            if (offlineSyncedAt is null) await ApplyPublishedSchedulesAsync(ct);
            var scheduleId = await ResolveProductionScheduleAsync(data, ct);
            var batch = new FactoryProductionBatch { Id = Guid.NewGuid(), ProductionScheduleId = scheduleId, Code = BatchCode(data.FactoryCode, data.ProductionDate, data.ProductionLine, sequence),
                SupplementalCartonCount = data.SupplementalCartonCount ?? 0, SupplementReason = data.SupplementReason,
                SupplementReference = string.IsNullOrWhiteSpace(data.SupplementReference) ? null : data.SupplementReference.Trim(),
                FactoryCode = data.FactoryCode, ProductionLine = data.ProductionLine, DailySequence = sequence, ProductId = product.Id, Sku = product.Sku, ProductName = product.Name,
                ProductionDate = data.ProductionDate, ExpirationDate = expirationDate, UnitsPerCarton = spec.UnitsPerCarton,
                ShelfLifeHoursUsed = product.ShelfLifeHours, SkuMasterUpdatedAt = product.UpdatedAt, OfflineSkuSyncedAt = offlineSyncedAt,
                OperationKey = key, RequestHash = hash, CreatedByUserId = actor, CreatedAt = clock.GetUtcNow() };
            source.Add(batch);
            var identity = batch.Code[4..];
            var cartonSequence = 0; var unitSequence = 0;
            var pallet = new FactoryPallet { Id = Guid.NewGuid(), ProductionBatchId = batch.Id, Code = $"STOCK-{identity}" };
            source.Add(pallet);
            for (var c = 0; c < quantity; c++)
            {
                var carton = new FactoryCarton { Id = Guid.NewGuid(), PalletId = pallet.Id, Sequence = ++cartonSequence,
                    Code = $"CID-{identity}-{cartonSequence:D4}", IsSupplemental = c >= quantity - batch.SupplementalCartonCount };
                source.Add(carton);
                for (var u = 0; u < spec.UnitsPerCarton; u++)
                    source.Add(new FactoryProductUnit { Id = Guid.NewGuid(), CartonId = carton.Id, Sequence = ++unitSequence,
                        Code = $"UID-{identity}-{unitSequence:D6}" });
            }
            await source.SaveChangesAsync(ct); return batch.Id;
        }, ct);
    }

    public async Task<ReadyPalletView[]> ReadyPalletsAsync(CancellationToken ct)
    {
        var pallets = await (from p in source.Set<FactoryPallet>().AsNoTracking()
                             join b in source.Set<FactoryProductionBatch>().AsNoTracking() on p.ProductionBatchId equals b.Id
                             where p.Status == "Packed" && !p.Code.StartsWith("STOCK-")
                             orderby b.ProductionDate descending, b.DailySequence descending, p.Code
                             select new
                             {
                                 Pallet = p,
                                 Batch = b
                             }).Take(200).ToArrayAsync(ct);

        if (pallets.Length == 0) return [];
        var palletIds = pallets.Select(x => x.Pallet.Id).ToArray();
        var cartonCounts = await source.Set<FactoryCarton>().Where(c => palletIds.Contains(c.PalletId)).GroupBy(c => c.PalletId)
            .Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct);

        return pallets.Select(x =>
        {
            var cCount = cartonCounts.GetValueOrDefault(x.Pallet.Id);
            return new ReadyPalletView(
                x.Pallet.Id,
                x.Pallet.Code,
                x.Batch.Id,
                x.Batch.Code,
                x.Batch.Sku,
                x.Batch.ProductName,
                x.Batch.ProductionLine,
                x.Batch.ProductionDate,
                x.Batch.ExpirationDate,
                cCount,
                cCount * x.Batch.UnitsPerCarton
            );
        }).ToArray();
    }

    public Task<FactoryDispatchNoteSummary> CreateDispatchNoteAsync(CreateDispatchNoteRequest request, Guid actorId, string actorName, string accessToken, CancellationToken ct) => AtomicResult(async () =>
    {
        var byCarton = request.CartonLines is not null;
        var legacyIds = request.PalletIds ?? [];
        if (byCarton && (legacyIds.Length != 0 || request.OriginalPalletId.HasValue || request.Split is not null || request.RequestId is null || request.RequestId == Guid.Empty))
            throw FactoryException.Validation("Phiếu xuất theo thùng cần mã thao tác và dòng hàng hợp lệ.");
        if (!byCarton && ((legacyIds.Length == 0 && request.Split is null) || legacyIds.Distinct().Count() != legacyIds.Length || request.OriginalLineId.HasValue))
            throw FactoryException.Validation("Chọn các pallet khác nhau để lập phiếu xuất kho.");
        var requestHash = byCarton
            ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { actorId, request }))))
            : null;
        if (byCarton)
        {
            var prior = await source.Set<FactoryDispatchNote>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.RequestId, ct);
            if (prior is not null)
            {
                if (prior.RequestHash != requestHash)
                    throw FactoryException.Conflict("Khóa thao tác đã dùng cho nội dung xuất khác.");
                return (await SummarizeDispatchNotesAsync([prior], ct))[0];
            }
        }
        if (request.Note?.Trim().Length > 200) throw FactoryException.Validation("Ghi chú xuất xưởng tối đa 200 ký tự.");
        string? splitHash = null;
        if (request.Split is { } split)
        {
            if (legacyIds.Length != 0 || request.OriginalDispatchId is null || request.OriginalPalletId is null ||
                split.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(split.SourcePalletCode) || split.SourcePalletCode.Length > 100)
                throw FactoryException.Validation("Soạn pallet bù từ một pallet nguồn và phiếu xuất gốc.");
            var codes = SupplementCartonCodes(split.CartonCodes);
            request = request with { Split = split with { SourcePalletCode = split.SourcePalletCode.Trim(), CartonCodes = codes } };
            splitHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { actorId, request }))));
            var prior = await source.Set<FactoryDispatchNote>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == split.RequestId, ct);
            if (prior is not null)
            {
                if (prior.SplitRequestHash != splitHash) throw FactoryException.Conflict("Mã lần soạn bù đã dùng cho nội dung khác.");
                return (await SummarizeDispatchNotesAsync([prior], ct)).Single();
            }
        }

        var transport = await ResolveTransportAsync(request.VehicleId, request.DriverId, ct);
        var warehouse = await fscm.WarehouseAsync(request.DestinationWarehouseId, accessToken, ct);
        if (!warehouse.IsActive)
            throw FactoryException.Validation("Kho nhận hàng không hoạt động hoặc không tồn tại.");

        var existingPallets = byCarton ? await PrepareCartonDispatchLinesAsync(request.CartonLines!, request.OriginalDispatchId.HasValue, ct) : request.Split is null
            ? await source.Set<FactoryPallet>().Where(x => legacyIds.Contains(x.Id)).ToArrayAsync(ct)
            : await source.Set<FactoryPallet>().Where(x => x.Code == request.Split.SourcePalletCode).ToArrayAsync(ct);
        if (!byCarton && existingPallets.Length != (request.Split is null ? legacyIds.Length : 1))
            throw FactoryException.NotFound("Không tìm thấy pallet đã chọn.");

        if (existingPallets.Any(x => x.Status != "Packed" || (!byCarton && x.Code.StartsWith("STOCK-"))))
            throw FactoryException.Conflict("Chỉ có thể xuất các pallet ở trạng thái 'Đã đóng pallet' (Packed). Có pallet đã phát hành.");

        var batchIds = existingPallets.Select(p => p.ProductionBatchId).Distinct().ToArray();
        await EnsureProductionNotHeldAsync(batchIds, ct);
        var batches = await source.Set<FactoryProductionBatch>().AsNoTracking().Where(b => batchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct);

        var palletIds = existingPallets.Select(p => p.Id).ToArray();
        var cartonCounts = await source.Set<FactoryCarton>().Where(c => palletIds.Contains(c.PalletId)).GroupBy(c => c.PalletId)
            .Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct);

        FactoryPallet[] pallets = existingPallets;
        if (request.Split is { } packing)
        {
            var from = existingPallets.Single();
            var cartons = await source.Set<FactoryCarton>().Where(x => x.PalletId == from.Id && packing.CartonCodes.Contains(x.Code)).ToArrayAsync(ct);
            if (cartons.Length != packing.CartonCodes.Length)
                throw FactoryException.Conflict("Có CID không thuộc pallet nguồn hoặc đã được chuyển sang pallet khác.");
            if (cartons.Length >= cartonCounts.GetValueOrDefault(from.Id))
                throw FactoryException.Conflict("Để xuất toàn bộ pallet, dùng lựa chọn xuất nguyên pallet.");
            var packed = new FactoryPallet { Id = Guid.NewGuid(), ProductionBatchId = from.ProductionBatchId, Code = $"PID-BU-{packing.RequestId:N}" };
            source.Add(packed);
            from.Version++;
            foreach (var carton in cartons) carton.PalletId = packed.Id;
            cartonCounts[packed.Id] = cartons.Length;
            pallets = [packed];
        }
        var totalCartons = pallets.Sum(p => cartonCounts.GetValueOrDefault(p.Id));
        var totalUnits = pallets.Sum(p => cartonCounts.GetValueOrDefault(p.Id) * batches[p.ProductionBatchId].UnitsPerCarton);

        var replacement = await ValidateReplacementAsync(request, batches.Values, totalCartons, accessToken, ct);
        var factoryCode = batches.Values.First().FactoryCode;
        if (batches.Values.Any(b => b.FactoryCode != factoryCode))
            throw FactoryException.Validation("Các lô trên cùng phiếu phải thuộc cùng nhà máy.");
        var today = VietnamDate(clock.GetUtcNow());

        var prefix = $"PXN-{factoryCode}-{today:yyyyMMdd}-";
        var maxExisting = await source.Set<FactoryDispatchNote>()
            .Where(d => d.FactoryCode == factoryCode && d.Code.StartsWith(prefix))
            .Select(d => d.Code)
            .ToArrayAsync(ct);

        var nextSeq = 1;
        foreach (var code in maxExisting)
        {
            if (code.Length > prefix.Length && int.TryParse(code[prefix.Length..], out var s) && s >= nextSeq)
                nextSeq = s + 1;
        }

        var noteCode = DispatchNoteCode(factoryCode, today, nextSeq);
        var now = clock.GetUtcNow();
        var palletCodes = pallets.OrderBy(p => p.Code).Select(p => p.Code).ToArray();

        var dispatchNote = new FactoryDispatchNote
        {
            OriginalDispatchId = replacement?.OriginalDispatchId,
            OriginalPalletId = replacement?.OriginalPalletId,
            OriginalReceiptId = replacement?.OriginalReceiptId,
            Id = byCarton ? request.RequestId!.Value : request.Split?.RequestId ?? Guid.NewGuid(),
            RequestHash = requestHash,
            SplitFromPalletCode = request.Split?.SourcePalletCode,
            SplitRequestHash = splitHash,
            Code = noteCode,
            FactoryCode = factoryCode,
            DestinationWarehouseId = request.DestinationWarehouseId,
            DestinationWarehouseName = warehouse.Name,
            VehicleId = transport.Vehicle.Id,
            DriverId = transport.Driver.Id,
            VehicleNumber = transport.Vehicle.PlateNumber,
            DriverName = transport.Driver.FullName,
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            PalletCount = byCarton ? 0 : pallets.Length,
            CartonCount = totalCartons,
            UnitCount = totalUnits,
            DispatchedAt = now,
            CreatedByUserId = actorId,
            CreatedByName = actorName,
            PalletCodesJson = JsonSerializer.Serialize(palletCodes)
        };
        source.Add(dispatchNote);

        foreach (var p in pallets)
        {
            p.Status = "Dispatched";
            p.DestinationWarehouseId = request.DestinationWarehouseId;
            p.DispatchedAt = now;
            p.DispatchNoteId = dispatchNote.Id;
            p.DispatchCode = dispatchNote.Code;
            p.Version++;
        }

        await source.SaveChangesAsync(ct);

        return new FactoryDispatchNoteSummary(
            dispatchNote.Id,
            dispatchNote.Code,
            dispatchNote.FactoryCode,
            dispatchNote.DestinationWarehouseId,
            dispatchNote.DestinationWarehouseName,
            dispatchNote.VehicleNumber,
            dispatchNote.DriverName,
            dispatchNote.Note,
            dispatchNote.PalletCount,
            dispatchNote.CartonCount,
            dispatchNote.UnitCount,
            dispatchNote.DispatchedAt,
            dispatchNote.CreatedByName,
            "Dispatched",
            palletCodes
        );
    }, ct);

    public async Task<FactoryDispatchNoteSummary[]> ListDispatchNotesAsync(CancellationToken ct)
    {
        var notes = await source.Set<FactoryDispatchNote>().AsNoTracking()
            .OrderByDescending(x => x.DispatchedAt)
            .ThenByDescending(x => x.Code)
            .Take(100)
            .ToArrayAsync(ct);

        return await SummarizeDispatchNotesAsync(notes, ct);
    }

    public async Task<FactoryDispatchNotePage> PageDispatchNotesAsync(string? search, string? status, int page, int pageSize, CancellationToken ct, bool oldestFirst = false)
    {
        search = search?.Trim();
        if (page < 1 || pageSize is < 1 or > 100 || search?.Length > 200)
            throw FactoryException.Validation("Số trang, số dòng hoặc từ khóa tìm kiếm không hợp lệ.");

        var query = source.Set<FactoryDispatchNote>().AsNoTracking();
        if (!string.IsNullOrEmpty(search))
        {
            const string escape = "\\";
            var pattern = "%" + search.Replace(escape, escape + escape).Replace("%", escape + "%").Replace("_", escape + "_") + "%";
            query = query.Where(note => EF.Functions.ILike(note.Code, pattern, escape)
                || EF.Functions.ILike(note.DestinationWarehouseName, pattern, escape)
                || EF.Functions.ILike(note.VehicleNumber ?? "", pattern, escape)
                || EF.Functions.ILike(note.DriverName ?? "", pattern, escape));
        }

        // Match the received-pallet rules used when displaying the dispatch note status.
        var pallets = source.Set<FactoryPallet>();
        query = status?.Trim() switch
        {
            null or "" => query,
            "Dispatched" => query.Where(note => !pallets.Any(p => p.DispatchNoteId == note.Id && p.Status == "Received")),
            "PartiallyReceived" => query.Where(note => pallets.Any(p => p.DispatchNoteId == note.Id && p.Status == "Received")
                && pallets.Any(p => p.DispatchNoteId == note.Id && p.Status != "Received")),
            "Received" => query.Where(note => pallets.Any(p => p.DispatchNoteId == note.Id && p.Status == "Received")
                && !pallets.Any(p => p.DispatchNoteId == note.Id && p.Status != "Received")),
            _ => throw FactoryException.Validation("Trạng thái phiếu xuất không hợp lệ.")
        };

        var total = await query.CountAsync(ct);
        page = Math.Min(page, Math.Max(1, (int)Math.Ceiling((double)total / pageSize)));
        var sorted = oldestFirst ? query.OrderBy(x => x.DispatchedAt).ThenBy(x => x.Code)
            : query.OrderByDescending(x => x.DispatchedAt).ThenByDescending(x => x.Code);
        var notes = await sorted.ThenBy(x => x.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
        return new(await SummarizeDispatchNotesAsync(notes, ct), page, pageSize, total);
    }

    private async Task<FactoryDispatchNoteSummary[]> SummarizeDispatchNotesAsync(FactoryDispatchNote[] notes, CancellationToken ct)
    {
        if (notes.Length == 0) return [];
        var noteIds = notes.Select(n => n.Id).ToArray();

        var palletStatuses = await source.Set<FactoryPallet>().AsNoTracking()
            .Where(p => p.DispatchNoteId.HasValue && noteIds.Contains(p.DispatchNoteId.Value))
            .Select(p => new { NoteId = p.DispatchNoteId!.Value, p.Status })
            .ToArrayAsync(ct);

        var statusesByNote = palletStatuses.GroupBy(x => x.NoteId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Status).ToArray());

        return notes.Select(n =>
        {
            var pStatuses = statusesByNote.GetValueOrDefault(n.Id) ?? [];
            string noteStatus;
            if (pStatuses.Length > 0 && pStatuses.All(s => s == "Received")) noteStatus = "Received";
            else if (pStatuses.Any(s => s == "Received")) noteStatus = "PartiallyReceived";
            else noteStatus = "Dispatched";

            string[] palletCodes = [];
            try { palletCodes = JsonSerializer.Deserialize<string[]>(n.PalletCodesJson) ?? []; } catch { }

            return new FactoryDispatchNoteSummary(
                n.Id, n.Code, n.FactoryCode, n.DestinationWarehouseId, n.DestinationWarehouseName,
                n.VehicleNumber, n.DriverName, n.Note, n.PalletCount, n.CartonCount, n.UnitCount,
                n.DispatchedAt, n.CreatedByName, noteStatus, palletCodes
            );
        }).ToArray();
    }

    public async Task<FactoryDispatchNoteDetail> DispatchNoteDetailAsync(Guid id, CancellationToken ct)
    {
        var note = await source.Set<FactoryDispatchNote>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw FactoryException.NotFound("Không tìm thấy phiếu xuất xưởng.");

        var pallets = await (from p in source.Set<FactoryPallet>().AsNoTracking()
                             join b in source.Set<FactoryProductionBatch>().AsNoTracking() on p.ProductionBatchId equals b.Id
                             where p.DispatchNoteId == id || p.DispatchCode == note.Code
                             orderby p.Code
                             select new { Pallet = p, Batch = b }).ToArrayAsync(ct);

        var palletIds = pallets.Select(x => x.Pallet.Id).ToArray();
        var cartonCounts = await source.Set<FactoryCarton>().Where(c => palletIds.Contains(c.PalletId)).GroupBy(c => c.PalletId)
            .Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct);

        var reconciliation = await ReceiptReconciliationsAsync(pallets.Select(x => x.Pallet).ToArray(), ct);
        var items = pallets.Select(x =>
        {
            var cCount = cartonCounts.GetValueOrDefault(x.Pallet.Id);
            return new FactoryDispatchPalletItem(
                x.Pallet.Id,
                x.Pallet.Code,
                x.Batch.Code,
                x.Batch.Sku,
                x.Batch.ProductName,
                x.Batch.ProductionDate,
                x.Batch.ExpirationDate,
                cCount,
                cCount * x.Batch.UnitsPerCarton,
                x.Pallet.Status,
                x.Pallet.ReceivedAt,
                x.Pallet.ReceiptInspectionJson,
                reconciliation.GetValueOrDefault(x.Pallet.Id)
            );
        }).ToArray();

        string status;
        if (items.Length > 0 && items.All(i => i.Status == "Received")) status = "Received";
        else if (items.Any(i => i.Status == "Received")) status = "PartiallyReceived";
        else status = "Dispatched";

        return new FactoryDispatchNoteDetail(note, items, status);
    }

    public Task<Guid> DispatchAsync(Guid batchId, Guid destination, string accessToken, CancellationToken ct, Guid[]? palletIds = null,
        Guid? vehicleId = null, Guid? driverId = null, string? note = null) => Atomic(async () => {
        if (note?.Trim().Length > 200) throw FactoryException.Validation("Ghi chú xuất xưởng tối đa 200 ký tự.");
        var warehouse = await fscm.WarehouseAsync(destination, accessToken, ct);
        if (!warehouse.IsActive)
            throw FactoryException.Validation("Kho đích không hoạt động.");
        if (palletIds is not null && (palletIds.Length == 0 || palletIds.Distinct().Count() != palletIds.Length))
            throw FactoryException.Validation("Chọn ít nhất một pallet, không trùng mã.");
        var pallets = await source.Set<FactoryPallet>().Where(x => x.ProductionBatchId == batchId && (palletIds == null || palletIds.Contains(x.Id))).ToArrayAsync(ct);
        if (palletIds is not null && pallets.Length != palletIds.Length)
            throw FactoryException.Validation("Pallet đã chọn không thuộc lô này.");
        if (pallets.Length == 0) throw FactoryException.NotFound("Không tìm thấy batch nhà máy.");
        if (pallets.Any(x => !x.Code.StartsWith("PID-", StringComparison.Ordinal)))
            throw FactoryException.Validation("Lập phiếu xuất theo số thùng của lô này.");
        if (pallets.All(x => x.Status != "Packed" && x.DestinationWarehouseId == destination)) return batchId;
        if (pallets.Any(x => x.Status != "Packed")) throw FactoryException.Conflict("Pallet đã phát hành; không đổi kho đích. Chỉ chọn pallet chưa xuất.");
        var transport = await ResolveTransportAsync(vehicleId, driverId, ct);

        await EnsureProductionNotHeldAsync([batchId], ct);
        var batch = await source.Set<FactoryProductionBatch>().AsNoTracking().SingleAsync(b => b.Id == batchId, ct);
        var pIds = pallets.Select(p => p.Id).ToArray();
        var cartonCounts = await source.Set<FactoryCarton>().Where(c => pIds.Contains(c.PalletId)).GroupBy(c => c.PalletId)
            .Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        var totalCartons = pallets.Sum(p => cartonCounts.GetValueOrDefault(p.Id));
        var totalUnits = totalCartons * batch.UnitsPerCarton;

        var today = VietnamDate(clock.GetUtcNow());
        var prefix = $"PXN-{batch.FactoryCode}-{today:yyyyMMdd}-";
        var maxExisting = await source.Set<FactoryDispatchNote>()
            .Where(d => d.FactoryCode == batch.FactoryCode && d.Code.StartsWith(prefix))
            .Select(d => d.Code).ToArrayAsync(ct);
        var nextSeq = 1;
        foreach (var code in maxExisting)
        {
            if (code.Length > prefix.Length && int.TryParse(code[prefix.Length..], out var s) && s >= nextSeq) nextSeq = s + 1;
        }
        var now = clock.GetUtcNow();
        var dispatchNote = new FactoryDispatchNote
        {
            Id = Guid.NewGuid(),
            Code = DispatchNoteCode(batch.FactoryCode, today, nextSeq),
            FactoryCode = batch.FactoryCode,
            DestinationWarehouseId = destination,
            DestinationWarehouseName = warehouse.Name,
            VehicleId = transport.Vehicle.Id,
            DriverId = transport.Driver.Id,
            VehicleNumber = transport.Vehicle.PlateNumber,
            DriverName = transport.Driver.FullName,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            PalletCount = pallets.Length,
            CartonCount = totalCartons,
            UnitCount = totalUnits,
            DispatchedAt = now,
            CreatedByUserId = batch.CreatedByUserId,
            CreatedByName = "Admin",
            PalletCodesJson = JsonSerializer.Serialize(pallets.OrderBy(p => p.Code).Select(p => p.Code).ToArray())
        };
        source.Add(dispatchNote);

        foreach (var p in pallets) {
            p.Status = "Dispatched";
            p.DestinationWarehouseId = destination;
            p.DispatchedAt = now;
            p.DispatchNoteId = dispatchNote.Id;
            p.DispatchCode = dispatchNote.Code;
            p.Version++;
        }
        await source.SaveChangesAsync(ct); return batchId;
    }, ct);

    // The receipt module consumes a manifest; it never guesses the contents from the QR string.
    public IQueryable<DispatchedPallet> DispatchedQuery(Guid[] warehouseIds) =>
        from pallet in source.Set<FactoryPallet>().AsNoTracking()
        join batch in source.Set<FactoryProductionBatch>().AsNoTracking() on pallet.ProductionBatchId equals batch.Id
        join note in source.Set<FactoryDispatchNote>().AsNoTracking() on pallet.DispatchNoteId equals note.Id into notes
        from note in notes.DefaultIfEmpty()
        where pallet.Status == "Dispatched" && pallet.DestinationWarehouseId.HasValue
            && warehouseIds.Contains(pallet.DestinationWarehouseId.Value)
            && (note == null || note.OriginalReceiptId == null)
        orderby pallet.DispatchedAt, pallet.Code
        select new DispatchedPallet(pallet.Id, pallet.Code, pallet.DestinationWarehouseId!.Value,
            pallet.DispatchedAt, batch.Code, batch.Sku, batch.ProductName,
            source.Set<FactoryCarton>().Count(c => c.PalletId == pallet.Id), batch.ExpirationDate,
            pallet.DispatchNoteId, note != null ? note.Code : pallet.DispatchCode,
            note != null ? note.VehicleNumber : null, note != null ? note.DriverName : null);

    public Task<DispatchedPallet[]> DispatchedAsync(Guid[] warehouseIds, CancellationToken ct)
    {
        if (warehouseIds.Length is < 1 or > 500 || warehouseIds.Contains(Guid.Empty))
            throw FactoryException.Validation("Cần danh sách kho nhận hợp lệ (tối đa 500 kho).");
        return DispatchedQuery(warehouseIds.Distinct().ToArray()).ToArrayAsync(ct);
    }

    /// <summary>Integration: which dispatch note each pallet left on, so FSCM can group older per-pallet receipts.</summary>
    public async Task<PalletDispatchInfo[]> PalletDispatchInfoAsync(Guid[] palletIds, CancellationToken ct)
    {
        if (palletIds.Length is < 1 or > 500 || palletIds.Contains(Guid.Empty))
            throw FactoryException.Validation("Cần danh sách pallet hợp lệ (tối đa 500 pallet).");
        var ids = palletIds.Distinct().ToArray();
        return await source.Set<FactoryPallet>().AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new PalletDispatchInfo(p.Id, p.DispatchNoteId, p.DispatchCode)).ToArrayAsync(ct);
    }

    public async Task<PalletManifest> ManifestAsync(string code, CancellationToken ct)
    {
        var pallet = await source.Set<FactoryPallet>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == code, ct)
            ?? throw FactoryException.NotFound("Không tìm thấy pallet trong traceability nhà máy.");
        var batch = await source.Set<FactoryProductionBatch>().AsNoTracking().SingleAsync(x => x.Id == pallet.ProductionBatchId, ct);
        var replacement = await source.Set<FactoryDispatchNote>().Where(x => x.Id == pallet.DispatchNoteId && x.OriginalReceiptId != null)
            .Select(x => new FactoryReplacementSource(x.OriginalDispatchId!.Value, x.OriginalPalletId!.Value, x.OriginalReceiptId!.Value, x.Code))
            .SingleOrDefaultAsync(ct);
        return new(pallet, batch, batch.Sku, batch.ProductName,
            await source.Set<FactoryCarton>().AsNoTracking().Where(x => x.PalletId == pallet.Id).OrderBy(x => x.Sequence).ToArrayAsync(ct), replacement);
    }

    public async Task<SourceTrace> TraceAsync(string code, CancellationToken ct)
    {
        code = code.Trim();
        var unit = await source.Set<FactoryProductUnit>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == code, ct);
        var cartonId = unit?.CartonId;
        var carton = await source.Set<FactoryCarton>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == code || x.Id == cartonId, ct);
        var palletId = carton?.PalletId;
        var pallet = await source.Set<FactoryPallet>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == code || x.Id == palletId, ct);
        var batchId = pallet?.ProductionBatchId;
        var batch = await source.Set<FactoryProductionBatch>().AsNoTracking().SingleOrDefaultAsync(x => x.Code == code || x.Id == batchId, ct)
            ?? throw FactoryException.NotFound("Không tìm thấy mã traceability.");
        var selectedPalletId = pallet?.Id;
        var pallets = source.Set<FactoryPallet>().Where(x => x.ProductionBatchId == batch.Id && (selectedPalletId == null || x.Id == selectedPalletId));
        var codes = carton is not null ? new[] { carton.Code } : await source.Set<FactoryCarton>()
            .Where(c => pallets.Any(p => p.Id == c.PalletId)).Select(c => c.Code).ToArrayAsync(ct);
        var destinations = await pallets.Where(p => p.DestinationWarehouseId.HasValue).Select(p => p.DestinationWarehouseId!.Value).Distinct().ToArrayAsync(ct);
        var units = carton is null ? [] : await source.Set<FactoryProductUnit>().AsNoTracking().Where(x => x.CartonId == carton.Id).OrderBy(x => x.Sequence).ToArrayAsync(ct);
        return new(batch, batch.Sku, pallet, carton, unit, units, codes, destinations);
    }

    public Task<Guid> AcknowledgeReceiptAsync(ReceiptAcknowledgement receipt, CancellationToken ct) => Atomic(async () => {
        var pallet = await source.Set<FactoryPallet>().SingleOrDefaultAsync(x => x.Id == receipt.PalletId, ct)
            ?? throw FactoryException.NotFound("Không tìm thấy pallet gốc để đồng bộ nhận.");
        string? inspectionJson = null;
        if (receipt.ReceiptInspectionJson is not null) {
            var codes = await source.Set<FactoryCarton>().Where(x => x.PalletId == pallet.Id).Select(x => x.Code).ToArrayAsync(ct);
            try { inspectionJson = ReceiptInspection.Normalize(codes, ReceiptInspection.Read(receipt.ReceiptInspectionJson)); }
            catch (Exception e) when (e is ArgumentException or System.Text.Json.JsonException) { throw FactoryException.Conflict("Biên bản kiểm đếm không hợp lệ."); }
        }
        if (pallet.Status == "Received" && pallet.ReceiptDocumentId == receipt.ReceiptDocumentId && pallet.DestinationWarehouseId == receipt.WarehouseId) {
            if (pallet.ReceiptInspectionJson != inspectionJson) throw FactoryException.Conflict("ACK khác kết quả đã nhận.");
            return pallet.Id;
        }
        if (pallet.Status != "Dispatched" || pallet.DestinationWarehouseId != receipt.WarehouseId)
            throw FactoryException.Conflict("Thông tin nhận pallet không khớp chuyến nhà máy.");
        pallet.Status = "Received"; pallet.ReceiptDocumentId = receipt.ReceiptDocumentId;
        pallet.ReceivedAt = receipt.ReceivedAt; pallet.ReceiptInspectionJson = inspectionJson; pallet.Version++;
        await source.SaveChangesAsync(ct); return pallet.Id;
    }, ct);

    private Task<Guid> Atomic(Func<Task<Guid>> action, CancellationToken ct) => AtomicResult(action, ct);

    private async Task<T> AtomicResult<T>(Func<Task<T>> action, CancellationToken ct)
    {
        try { return await source.Database.CreateExecutionStrategy().ExecuteAsync(async () => {
            source.ChangeTracker.Clear();
            await using var tx = await source.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var result = await action(); await tx.CommitAsync(ct); return result;
        }); }
        catch (Exception e) when (e.GetBaseException() is PostgresException
            { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected })
        { throw FactoryException.Conflict("Có thao tác đồng thời; tải lại và quét/thử lại. Không cộng tồn hai lần."); }
        catch (DbUpdateConcurrencyException) { throw FactoryException.Conflict("Dữ liệu đã thay đổi, tải lại rồi thử lại."); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { throw FactoryException.Conflict("Mã hoặc khóa thao tác đã tồn tại; thử lại cùng khóa thao tác."); }
    }
}
