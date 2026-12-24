using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;

namespace Fscm.Traceability.Services;

public sealed partial class ProductionService
{
    private static bool IsLineCode(string? code) => code is { Length: 1 } && code[0] is >= 'A' and <= 'Z';

    private async Task RequireLineAsync(string code, CancellationToken ct)
    {
        if (!await source.Set<FactoryProductionLine>().AnyAsync(x => x.Code == code, ct))
            throw FactoryException.Validation("Line sản xuất không còn trong danh mục. Vui lòng tải lại và chọn line khác.");
    }

    public Task<FactoryProductionLine> SaveProductionLineAsync(string? existingCode, SaveProductionLineRequest request, CancellationToken ct)
        => AtomicResult(async () =>
        {
            var code = request.Code?.Trim().ToUpperInvariant();
            var name = request.Name?.Trim();
            if (!IsLineCode(code)) throw FactoryException.Validation("Mã line phải là một chữ cái từ A đến Z.");
            if (string.IsNullOrWhiteSpace(name) || name.Length > 80)
                throw FactoryException.Validation("Nhập tên line, tối đa 80 ký tự.");
            if (existingCode is not null && existingCode != code)
                throw FactoryException.Validation("Không thể đổi mã line đã tạo.");

            var line = await source.Set<FactoryProductionLine>().FindAsync([code], ct);
            if (existingCode is null)
            {
                if (line is not null) throw FactoryException.Conflict("Mã line đã tồn tại.");
                line = new FactoryProductionLine { Code = code!, Name = name };
                source.Add(line);
            }
            else
            {
                if (line is null) throw FactoryException.NotFound("Không tìm thấy line sản xuất.");
                line.Name = name;
            }
            await source.SaveChangesAsync(ct);
            return line;
        }, ct);

    public Task DeleteProductionLineAsync(string code, CancellationToken ct) => AtomicResult(async () =>
    {
        var line = await source.Set<FactoryProductionLine>().FindAsync([code], ct)
            ?? throw FactoryException.NotFound("Không tìm thấy line sản xuất.");
        if (await source.Set<FactoryProductionLine>().CountAsync(ct) <= 1)
            throw FactoryException.Conflict("Cần giữ ít nhất một line sản xuất.");
        var rules = await source.Set<FactoryLineSkuRule>().Where(x => x.ProductionLine == code).ToArrayAsync(ct);
        source.RemoveRange(rules);
        source.Remove(line);
        await source.SaveChangesAsync(ct);
        return true;
    }, ct);
}
