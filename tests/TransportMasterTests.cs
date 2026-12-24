using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Fscm.Traceability.Services;
using Npgsql;
using System.Reflection;

public sealed class TransportMasterTests
{
    [Fact]
    public void Dispatch_keeps_nullable_master_references_for_existing_notes()
    {
        using var db = new FactoryDbContext(new DbContextOptionsBuilder<FactoryDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=postgres").Options);
        var note = db.Model.FindEntityType(typeof(FactoryDispatchNote))!;
        Assert.NotNull(note.FindProperty("VehicleId"));
        Assert.NotNull(note.FindProperty("DriverId"));
        Assert.True(note.FindProperty("VehicleId")!.IsNullable);
        Assert.True(note.FindProperty("DriverId")!.IsNullable);
    }

    [PostgresFact]
    public async Task Production_line_catalog_seeds_existing_codes_and_supports_new_lines()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_FACTORY_TEST_POSTGRES"))
        { Database = "fscm_factory_lines_" + Guid.NewGuid().ToString("N")[..8] };
        await using var db = new FactoryDbContext(new DbContextOptionsBuilder<FactoryDbContext>().UseNpgsql(connection.ConnectionString).Options);
        var ct = CancellationToken.None;
        try
        {
            await db.Database.MigrateAsync(ct);
            var gateway = DispatchProxy.Create<IFscmGateway, TransportGateway>();
            var service = new ProductionService(db, gateway, TimeProvider.System,
                new FactorySkuMasterService(db, gateway, new ConfigurationBuilder().Build(), TimeProvider.System));
            Assert.Equal(new[] { "A", "B", "C", "D" }, (await service.GetStandardsAsync(ct)).Lines.Select(line => line.Code));
            var line = await service.SaveProductionLineAsync(null, new(" e ", "Line sữa"), ct);
            Assert.Equal("E", line.Code);
            Assert.Equal("Line lạnh", (await service.SaveProductionLineAsync("E", new("E", "Line lạnh"), ct)).Name);
            await Assert.ThrowsAsync<FactoryException>(() => service.SaveProductionLineAsync("E", new("F", "Line F"), ct));
            await service.DeleteProductionLineAsync("E", ct);
            Assert.DoesNotContain((await service.GetStandardsAsync(ct)).Lines, line => line.Code == "E");
        }
        finally
        {
            await db.Database.EnsureDeletedAsync(ct);
        }
    }

    [PostgresFact]
    public async Task Catalog_and_every_dispatch_path_use_active_records_and_preserve_history()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_FACTORY_TEST_POSTGRES"))
        { Database = "fscm_factory_transport_" + Guid.NewGuid().ToString("N")[..8] };
        await using var db = new FactoryDbContext(new DbContextOptionsBuilder<FactoryDbContext>().UseNpgsql(connection.ConnectionString).Options);
        var ct = CancellationToken.None;
        try
        {
            // Upgrade an existing schema/dispatch before adding nullable master references.
            await db.GetService<IMigrator>().MigrateAsync("20261203102356_PackFactorySupplementCartons", ct);
            var legacyId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FACTORY_DISPATCH_NOTE" ("Id","Code","FactoryCode","DestinationWarehouseId","DestinationWarehouseName",
                "VehicleNumber","DriverName","PalletCount","CartonCount","UnitCount","DispatchedAt","CreatedByUserId","CreatedByName","PalletCodesJson")
                VALUES ({legacyId},'LEGACY','F01',{Guid.NewGuid()},'Kho cũ','XE-CU','Tài xế cũ',0,0,0,{DateTimeOffset.UtcNow},{Guid.NewGuid()},'Admin','[]')
                """, ct);
            await db.Database.MigrateAsync(ct);
            var gateway = DispatchProxy.Create<IFscmGateway, TransportGateway>();
            var stub = (TransportGateway)(object)gateway;
            var service = new ProductionService(db, gateway, TimeProvider.System,
                new FactorySkuMasterService(db, gateway, new ConfigurationBuilder().Build(), TimeProvider.System));
            var actor = Guid.NewGuid();
            var vehicleRequest = new SaveFactoryVehicle(" 59c-123.45 ", "Xe tải lạnh", 100);
            var driverRequest = new SaveFactoryDriver("tx01", "Nguyễn Văn A", "0901234567", "gplx01");
            var vehicle = await service.SaveVehicleAsync(null, vehicleRequest, actor, ct);
            var driver = await service.SaveDriverAsync(null, driverRequest, actor, ct);
            Assert.Equal("59C-123.45", vehicle.PlateNumber);
            Assert.Equal("TX01", driver.Code);
            Assert.Equal(actor, driver.UpdatedByUserId);
            Assert.DoesNotContain((await service.TransportCatalogAsync(ct)).Vehicles, x => !x.IsActive);
            await Assert.ThrowsAsync<FactoryException>(() => service.SaveVehicleAsync(null, vehicleRequest with { PlateNumber = "59c12345" }, actor, ct));
            await Assert.ThrowsAsync<FactoryException>(() => service.SaveDriverAsync(null, driverRequest with { Code = "TX02" }, actor, ct));
            await Assert.ThrowsAsync<FactoryException>(() => service.SaveVehicleAsync(null, vehicleRequest with { Capacity = 0 }, actor, ct));
            await Assert.ThrowsAsync<FactoryException>(() => service.SaveDriverAsync(null, driverRequest with { FullName = " " }, actor, ct));
            await Assert.ThrowsAsync<FactoryException>(() => service.SaveVehicleAsync(vehicle.Id, vehicleRequest with { PlateNumber = "51C-999.99" }, actor, ct));
            await Assert.ThrowsAsync<FactoryException>(() => service.SaveDriverAsync(driver.Id, driverRequest with { Code = "TX99" }, actor, ct));
            var batch = await SeedPalletAsync(db, 1);
            var request = new CreateDispatchNoteRequest(stub.WarehouseId, [batch.Pallet.Id], vehicle.Id, driver.Id);
            await Assert.ThrowsAsync<FactoryException>(() => service.CreateDispatchNoteAsync(request with { VehicleId = Guid.NewGuid() }, actor, "Admin", "token", ct));
            await Assert.ThrowsAsync<FactoryException>(() => service.CreateDispatchNoteAsync(request with { DriverId = null }, actor, "Admin", "token", ct));
            var note = await service.CreateDispatchNoteAsync(request, actor, "Admin", "token", ct);
            var issued = await db.Set<FactoryDispatchNote>().AsNoTracking().SingleAsync(x => x.Id == note.Id, ct);
            Assert.Equal(vehicle.Id, issued.VehicleId);
            await Assert.ThrowsAsync<FactoryException>(() => service.DeleteVehicleAsync(vehicle.Id, ct));
            await Assert.ThrowsAsync<FactoryException>(() => service.DeleteDriverAsync(driver.Id, ct));
            var unusedVehicle = await service.SaveVehicleAsync(null, vehicleRequest with { PlateNumber = "59C-123.46" }, actor, ct);
            var unusedDriver = await service.SaveDriverAsync(null, driverRequest with { Code = "TX02", LicenseNumber = "GPLX02" }, actor, ct);
            await service.DeleteVehicleAsync(unusedVehicle.Id, ct);
            await service.DeleteDriverAsync(unusedDriver.Id, ct);
            Assert.Equal(driver.Id, issued.DriverId);
            Assert.Equal("Nguyễn Văn A", issued.DriverName);
            var batch2 = await SeedPalletAsync(db, 2);
            await service.DispatchAsync(batch2.Batch.Id, stub.WarehouseId, "token", ct, [batch2.Pallet.Id], vehicle.Id, driver.Id);
            Assert.Equal(driver.Id, (await db.Set<FactoryDispatchNote>().AsNoTracking().SingleAsync(x => x.Code != "LEGACY" && x.Id != note.Id, ct)).DriverId);

            // A replacement split retains its operation replay after the selected master becomes inactive.
            db.ChangeTracker.Clear();
            var original = await db.Set<FactoryPallet>().SingleAsync(x => x.Id == batch.Pallet.Id, ct);
            original.Status = "Received"; original.ReceiptDocumentId = Guid.NewGuid();
            original.ReceiptInspectionJson = "[{\"CartonCode\":\"MISSING\",\"Disposition\":\"Missing\"}]";
            await db.SaveChangesAsync(ct);
            stub.Shortages = [new WarehouseShortage(original.Code, ["MISSING"], [], "PNK01", "Posted")];
            var replacement = await SeedPalletAsync(db, 3, batch.Batch.ProductId, 2);
            var split = new PackReplacementPallet(Guid.NewGuid(), replacement.Pallet.Code, [replacement.CartonCodes[0]]);
            var splitRequest = new CreateDispatchNoteRequest(stub.WarehouseId, [], vehicle.Id, driver.Id, OriginalDispatchId: note.Id, OriginalPalletId: original.Id, Split: split);
            var replacementNote = await service.CreateDispatchNoteAsync(splitRequest, actor, "Admin", "token", ct);
            Assert.Equal(1, replacementNote.CartonCount);
            await service.SaveDriverAsync(driver.Id, driverRequest with { FullName = "Tên mới", IsActive = false }, actor, ct);
            var replay = await service.CreateDispatchNoteAsync(splitRequest, actor, "Admin", "token", ct);
            Assert.Equal(replacementNote.Id, replay.Id);
            Assert.Equal("Nguyễn Văn A", replay.DriverName);
            var batch4 = await SeedPalletAsync(db, 4);
            await Assert.ThrowsAsync<FactoryException>(() => service.DispatchAsync(batch4.Batch.Id, stub.WarehouseId, "token", ct, [batch4.Pallet.Id], vehicle.Id, driver.Id));
            await service.SaveDriverAsync(driver.Id, driverRequest with { FullName = "Tên mới" }, actor, ct);
            await service.SaveVehicleAsync(vehicle.Id, vehicleRequest with { IsActive = false }, actor, ct);
            await Assert.ThrowsAsync<FactoryException>(() => service.CreateDispatchNoteAsync(request with { PalletIds = [batch4.Pallet.Id] }, actor, "Admin", "token", ct));
            db.ChangeTracker.Clear();
            Assert.Equal("Packed", (await db.Set<FactoryPallet>().SingleAsync(x => x.Id == batch4.Pallet.Id, ct)).Status);
            var old = await db.Set<FactoryDispatchNote>().AsNoTracking().SingleAsync(x => x.Id == legacyId, ct);
            Assert.Null(old.VehicleId); Assert.Null(old.DriverId); Assert.Equal("Tài xế cũ", old.DriverName);
            Assert.Equal("Nguyễn Văn A", (await service.DispatchNoteDetailAsync(note.Id, ct)).Note.DriverName);
        }
        finally
        {
            Assert.StartsWith("fscm_factory_transport_", connection.Database);
            await db.Database.EnsureDeletedAsync(ct);
        }
    }

    private static async Task<(FactoryProductionBatch Batch, FactoryPallet Pallet, string[] CartonCodes)> SeedPalletAsync(FactoryDbContext db, int seq, Guid? productId = null, int cartons = 1)
    {
        var today = ProductionService.VietnamDate(DateTimeOffset.UtcNow);
        var batch = new FactoryProductionBatch { Id = Guid.NewGuid(), Code = "BID-TEST-" + seq, FactoryCode = "F01", ProductionLine = "A",
            ProductId = productId ?? Guid.NewGuid(), Sku = "SKU01", ProductName = "Sản phẩm", DailySequence = seq, ProductionDate = today,
            ExpirationDate = today.AddDays(7), UnitsPerCarton = 12, OperationKey = "seed-" + seq, RequestHash = "hash",
            CreatedByUserId = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow };
        var pallet = new FactoryPallet { Id = Guid.NewGuid(), Code = "PID-TEST-" + seq, ProductionBatchId = batch.Id };
        var codes = Enumerable.Range(1, cartons).Select(i => "CID-TEST-" + seq + "-" + i).ToArray();
        db.AddRange(batch, pallet);
        foreach (var code in codes) db.Add(new FactoryCarton { Id = Guid.NewGuid(), PalletId = pallet.Id, Code = code, Sequence = Array.IndexOf(codes, code) + 1 });
        await db.SaveChangesAsync();
        return (batch, pallet, codes);
    }
}

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FSCM_FACTORY_TEST_POSTGRES")))
            Skip = "Set FSCM_FACTORY_TEST_POSTGRES to run the isolated PostgreSQL workflow.";
    }
}

public class TransportGateway : DispatchProxy
{
    public Guid WarehouseId { get; } = Guid.NewGuid();
    public WarehouseShortage[] Shortages { get; set; } = [];
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
    {
        nameof(IFscmGateway.WarehouseAsync) => Task.FromResult(new FscmWarehouse(WarehouseId, "WH01", "Kho thử nghiệm", true)),
        nameof(IFscmGateway.HeldProductionIdsAsync) => Task.FromResult(Array.Empty<Guid>()),
        nameof(IFscmGateway.ReceiptShortagesAsync) => Task.FromResult(Shortages),
        _ => throw new InvalidOperationException("Unexpected FSCM call: " + targetMethod?.Name)
    };
}
