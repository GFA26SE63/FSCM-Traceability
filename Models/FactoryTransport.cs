namespace Fscm.Traceability.Models;

public sealed class FactoryVehicle
{
    public Guid Id { get; set; }
    public string PlateNumber { get; set; } = "";
    public string PlateKey { get; set; } = "";
    public string VehicleType { get; set; } = "";
    public int Capacity { get; set; }
    public bool IsActive { get; set; } = true;
    public Guid UpdatedByUserId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class FactoryDriver
{
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Phone { get; set; } = "";
    public string LicenseNumber { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public Guid UpdatedByUserId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed record SaveFactoryVehicle(string PlateNumber, string VehicleType, int Capacity, bool IsActive = true);
public sealed record SaveFactoryDriver(string Code, string FullName, string Phone, string LicenseNumber, bool IsActive = true);
public sealed record FactoryTransportCatalog(FactoryVehicle[] Vehicles, FactoryDriver[] Drivers);
