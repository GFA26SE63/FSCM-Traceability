using System.Text.RegularExpressions;
using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;

namespace Fscm.Traceability.Services;

public sealed partial class ProductionService
{
    public async Task<FactoryTransportCatalog> TransportCatalogAsync(CancellationToken ct) => new(
        await source.Set<FactoryVehicle>().AsNoTracking().OrderBy(x => x.PlateNumber).ToArrayAsync(ct),
        await source.Set<FactoryDriver>().AsNoTracking().OrderBy(x => x.Code).ToArrayAsync(ct));

    private static string TransportText(string? value, int max, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > max)
            throw FactoryException.Validation($"{label} là bắt buộc, tối đa {max} ký tự.");
        return value.Trim();
    }

    public Task<FactoryVehicle> SaveVehicleAsync(Guid? id, SaveFactoryVehicle request, Guid actor, CancellationToken ct) => AtomicResult(async () =>
    {
        var plate = Regex.Replace(TransportText(request.PlateNumber, 30, "Biển số xe").ToUpperInvariant(), @"\s", "");
        if (!Regex.IsMatch(plate, "^[A-Z0-9.-]+$") || !plate.Any(char.IsDigit))
            throw FactoryException.Validation("Biển số xe chỉ gồm chữ, số, dấu chấm và gạch ngang.");
        var key = Regex.Replace(plate, "[^A-Z0-9]", "");
        var type = TransportText(request.VehicleType, 50, "Loại xe");
        if (request.Capacity <= 0) throw FactoryException.Validation("Sức chứa phải lớn hơn 0 thùng.");
        var item = id.HasValue
            ? await source.Set<FactoryVehicle>().SingleOrDefaultAsync(x => x.Id == id.Value, ct)
                ?? throw FactoryException.NotFound("Không tìm thấy xe.")
            : new FactoryVehicle { Id = Guid.NewGuid(), PlateNumber = plate, PlateKey = key };
        if (item.PlateKey != key) throw FactoryException.Validation("Không đổi biển số của xe đã tạo.");
        if (await source.Set<FactoryVehicle>().AnyAsync(x => x.PlateKey == key && x.Id != item.Id, ct))
            throw FactoryException.Conflict("Biển số xe đã tồn tại trong danh mục.");
        item.VehicleType = type; item.Capacity = request.Capacity; item.IsActive = request.IsActive;
        item.UpdatedByUserId = actor; item.UpdatedAt = clock.GetUtcNow();
        if (!id.HasValue) source.Add(item);
        await source.SaveChangesAsync(ct);
        return item;
    }, ct);

    public Task<FactoryDriver> SaveDriverAsync(Guid? id, SaveFactoryDriver request, Guid actor, CancellationToken ct) => AtomicResult(async () =>
    {
        var code = TransportText(request.Code, 20, "Mã tài xế").ToUpperInvariant();
        if (!Regex.IsMatch(code, "^[A-Z0-9_-]+$")) throw FactoryException.Validation("Mã tài xế gồm chữ, số, gạch ngang hoặc gạch dưới.");
        var name = TransportText(request.FullName, 100, "Họ tên tài xế");
        var phone = TransportText(request.Phone, 30, "Số điện thoại");
        var license = Regex.Replace(TransportText(request.LicenseNumber, 80, "Số giấy phép lái xe").ToUpperInvariant(), @"\s", "");
        var item = id.HasValue
            ? await source.Set<FactoryDriver>().SingleOrDefaultAsync(x => x.Id == id.Value, ct)
                ?? throw FactoryException.NotFound("Không tìm thấy tài xế.")
            : new FactoryDriver { Id = Guid.NewGuid(), Code = code };
        if (item.Code != code) throw FactoryException.Validation("Không đổi mã tài xế đã tạo.");
        if (await source.Set<FactoryDriver>().AnyAsync(x => x.Id != item.Id && (x.Code == code || x.LicenseNumber == license), ct))
            throw FactoryException.Conflict("Mã tài xế hoặc giấy phép lái xe đã tồn tại trong danh mục.");
        item.FullName = name; item.Phone = phone; item.LicenseNumber = license; item.IsActive = request.IsActive;
        item.UpdatedByUserId = actor; item.UpdatedAt = clock.GetUtcNow();
        if (!id.HasValue) source.Add(item);
        await source.SaveChangesAsync(ct);
        return item;
    }, ct);

    public Task DeleteVehicleAsync(Guid id, CancellationToken ct) => AtomicResult(async () =>
    {
        var item = await source.Set<FactoryVehicle>().FindAsync([id], ct)
            ?? throw FactoryException.NotFound("Không tìm thấy xe.");
        if (await source.Set<FactoryDispatchNote>().AnyAsync(x => x.VehicleId == id, ct))
            throw FactoryException.Conflict("Xe đã có trên phiếu xuất. Có thể chỉnh sửa để ngừng sử dụng.");
        source.Remove(item);
        await source.SaveChangesAsync(ct);
        return true;
    }, ct);

    public Task DeleteDriverAsync(Guid id, CancellationToken ct) => AtomicResult(async () =>
    {
        var item = await source.Set<FactoryDriver>().FindAsync([id], ct)
            ?? throw FactoryException.NotFound("Không tìm thấy tài xế.");
        if (await source.Set<FactoryDispatchNote>().AnyAsync(x => x.DriverId == id, ct))
            throw FactoryException.Conflict("Tài xế đã có trên phiếu xuất. Có thể chỉnh sửa để ngừng sử dụng.");
        source.Remove(item);
        await source.SaveChangesAsync(ct);
        return true;
    }, ct);

    private async Task<(FactoryVehicle Vehicle, FactoryDriver Driver)> ResolveTransportAsync(Guid? vehicleId, Guid? driverId, CancellationToken ct)
    {
        var vehicle = await source.Set<FactoryVehicle>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == vehicleId && x.IsActive, ct)
            ?? throw FactoryException.Validation("Chọn xe đang hoạt động trong Master Data.");
        var driver = await source.Set<FactoryDriver>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == driverId && x.IsActive, ct)
            ?? throw FactoryException.Validation("Chọn tài xế đang hoạt động trong Master Data.");
        return (vehicle, driver);
    }
}
