using System.Reflection;
using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Fscm.Traceability.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

public class ProductionCoordinationTests
{
    [PostgresFact]
    public async Task Published_FSCM_revisions_retain_actuals_and_zero_removed_distributions()
    {
        await using var db = Database();
        try
        {
            await db.Database.MigrateAsync();
            var gateway = DispatchProxy.Create<IFscmGateway, CoordinationGateway>();
            var stub = (CoordinationGateway)(object)gateway;
            var service = new ProductionService(db, gateway, TimeProvider.System,
                new FactorySkuMasterService(db, gateway, new ConfigurationBuilder().Build(), TimeProvider.System));
            var ct = CancellationToken.None; var actor = Guid.NewGuid(); var today = ProductionService.VietnamDate(DateTimeOffset.UtcNow);
            await service.UpsertPackagingSpecAsync(new(stub.Product.Id, 1), actor, "test", ct);
            var scheduleId = Guid.NewGuid();
            var a = stub.Line(today, scheduleId, stub.WarehouseA, 60);
            var b = stub.Line(today, scheduleId, stub.WarehouseB, 40);
            Assert.Empty(await service.DeliverySupplyAsync(today, ct));
            stub.Publish(a, b);
            var plan = Assert.Single(await service.AvailableSchedulesAsync(stub.Product.Id, ct));
            Assert.Equal(scheduleId, plan.Id);
            Assert.Equal(100, plan.PublishedCartonCount);
            var publishedVersion = plan.PublishedVersion;
            var first = await service.DeliverySupplyAsync(today, ct);
            Assert.Equal(100, first.Sum(x => x.Quantity));
            Assert.All(first, row => Assert.Equal(publishedVersion, row.Version));
            stub.Publish(a);
            var rows = await service.DeliverySupplyAsync(today.AddDays(30), ct);
            Assert.Equal(60, rows.Sum(x => x.Quantity));
            Assert.Equal("Cancelled", rows.Single(x => x.Id == b.DistributionId).Status);
            Assert.All(rows, row => Assert.Equal(publishedVersion + 1, row.Version));
            var batchId = await service.SimulateAsync(new("F01", "A", stub.Product.Id, today, today.AddDays(30), 10), "actual", actor, "test", ct);
            db.ChangeTracker.Clear();
            Assert.Equal(plan.Id, (await db.Set<FactoryProductionBatch>().SingleAsync(x => x.Id == batchId)).ProductionScheduleId);
            Assert.Equal(60, (await service.DeliverySupplyAsync(today, ct)).Sum(x => x.Quantity));
            var pallet = await db.Set<FactoryPallet>().SingleAsync();
            pallet.Status = "Dispatched"; pallet.DestinationWarehouseId = stub.WarehouseA; pallet.DispatchedAt = DateTimeOffset.UtcNow;
            var cartons = await db.Set<FactoryCarton>().ToArrayAsync();
            await db.SaveChangesAsync();
            await service.AcknowledgeReceiptAsync(new(pallet.Id, Guid.NewGuid(), stub.WarehouseA, DateTimeOffset.UtcNow,
                ReceiptInspection.Normalize(cartons.Select(x => x.Code), cartons.Select((x,i) => new ReceiptCartonInspection(x.Code, i == 0 ? "Missing" : i == 1 ? "Damaged" : "Accepted", i < 2 ? "test" : null, i == 1 ? "Q" : null)).ToArray())), ct);
            var receiptRow = (await service.DeliverySupplyAsync(today, ct)).Single(x => x.Id == a.DistributionId);
            Assert.Equal(9, receiptRow.ReceivedQuantity); Assert.Equal(51, receiptRow.Quantity);
            var receipt = (await db.Set<FactoryPallet>().AsNoTracking().SingleAsync()).ReceiptDocumentId!.Value;
            var supplement = new ReceiptSupplementAcknowledgement(Guid.NewGuid(), "SUP-1", receipt, pallet.Id, pallet.Id,
                stub.WarehouseA, [cartons[0].Code], [cartons[0].Code], DateTimeOffset.UtcNow);
            await service.AcknowledgeReceiptSupplementAsync(supplement, ct);
            await service.AcknowledgeReceiptSupplementAsync(supplement, ct);
            receiptRow = (await service.DeliverySupplyAsync(today, ct)).Single(x => x.Id == a.DistributionId);
            Assert.Equal(10, receiptRow.ReceivedQuantity); Assert.Equal(50, receiptRow.Quantity);

            var actual = Assert.Single((await service.SchedulesAsync("day", today, ct)).Products);
            Assert.Equal(10, actual.ProducedQuantity);
            Assert.Equal(10, actual.DispatchedQuantity);
            Assert.Equal(10, actual.ReceivedQuantity);
            Assert.Equal(10, Assert.Single(actual.Warehouses).ReceivedQuantity);
            stub.Schedule = new([new DateOnly(today.Year, today.Month, 1)], []);
            Assert.All(await service.DeliverySupplyAsync(today, ct), x => { Assert.Equal("Cancelled", x.Status); Assert.Equal(0, x.Quantity); });
            Assert.Empty((await service.SchedulesAsync("day", today, ct)).Products);
            Assert.Empty(await service.AvailableSchedulesAsync(stub.Product.Id, ct));
            Assert.Equal(plan.Id, (await db.Set<FactoryProductionBatch>().SingleAsync(x => x.Id == batchId)).ProductionScheduleId);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
    [PostgresFact]
    public async Task Legacy_migration_preserves_source_identity_and_leaves_unassigned_plans_draft()
    {
        await using var db = Database();
        try
        {
            await Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db)
                .MigrateAsync("20261211153610_AddDeliverySupplyReadiness");
            var oldId = Guid.NewGuid(); var unknownId = Guid.NewGuid(); var product = Guid.NewGuid(); var warehouse = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FACTORY_PRODUCTION_SCHEDULE" ("Id","Period","StartDate","ProductId","Sku","ProductName","BatchCount","CartonsPerBatch","CartonCount","UpdatedByUserId","UpdatedAt","DestinationWarehouseId","ReadyAtWarehouseDate")
                VALUES ({oldId},'day',{new DateOnly(2026,12,10)},{product},'SKU','Legacy',1,1,40,{Guid.NewGuid()},{DateTimeOffset.UtcNow},{warehouse},{new DateOnly(2026,12,11)}),
                ({unknownId},'day',{new DateOnly(2026,12,11)},{product},'SKU','Unassigned',1,1,50,{Guid.NewGuid()},{DateTimeOffset.UtcNow},NULL,NULL)
                """);
            var historicBatch = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FACTORY_PRODUCTION_BATCH" ("Id","Code","FactoryCode","ProductionLine","DailySequence","ProductId","Sku","ProductName","ProductionDate","ExpirationDate","UnitsPerCarton","OperationKey","RequestHash","CreatedByUserId","CreatedAt")
                VALUES ({historicBatch},'BID-LEGACY','F01','A',1,{product},'SKU','Legacy',{new DateOnly(2026,12,10)},{new DateOnly(2027,1,9)},1,'historic','hash',{Guid.NewGuid()},{DateTimeOffset.UtcNow})
                """);
            await db.Database.MigrateAsync();
            Assert.Equal(oldId, (await db.Set<FactoryProductionBatch>().SingleAsync(x => x.Id == historicBatch)).ProductionScheduleId);
            var legacy = await db.Set<FactoryProductionSchedule>().SingleAsync(x => x.Id == oldId);
            Assert.Equal("Published", legacy.Status); Assert.Equal(1, legacy.Version);
            Assert.Equal(oldId, Assert.Single(legacy.ReleasedDistributions).Id);
            Assert.Equal(40, legacy.PublishedCartonCount);
            Assert.Equal("Draft", (await db.Set<FactoryProductionSchedule>().SingleAsync(x => x.Id == unknownId)).Status);
            Assert.False(db.Database.HasPendingModelChanges());
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [PostgresFact]
    public async Task Repeated_sync_is_idempotent_and_early_receipts_survive_warehouse_reassignment()
    {
        await using var db = Database();
        try
        {
            await db.Database.MigrateAsync();
            var gateway = DispatchProxy.Create<IFscmGateway, CoordinationGateway>(); var stub = (CoordinationGateway)(object)gateway;
            ProductionService Service(FactoryDbContext context) => new(context, gateway, TimeProvider.System,
                new FactorySkuMasterService(context, gateway, new ConfigurationBuilder().Build(), TimeProvider.System));
            var service = Service(db); var ct = CancellationToken.None; var actor = Guid.NewGuid();
            var today = ProductionService.VietnamDate(DateTimeOffset.UtcNow);
            await service.UpsertPackagingSpecAsync(new(stub.Product.Id, 1), actor, "test", ct);
            var scheduleId = Guid.NewGuid();
            var first = stub.Line(today.AddDays(1), scheduleId, stub.WarehouseA, 20);
            await Assert.ThrowsAsync<FactoryException>(() => service.SimulateAsync(new("F01","A",stub.Product.Id,today,today.AddDays(30),1,scheduleId), "missing", actor, "test", ct));
            stub.Publish(first);
            async Task<FactoryProductionSchedule> Read()
            {
                await using var other = new FactoryDbContext(new DbContextOptionsBuilder<FactoryDbContext>().UseNpgsql(db.Database.GetConnectionString()).Options);
                return Assert.Single(await Service(other).AvailableSchedulesAsync(stub.Product.Id, ct));
            }
            var concurrent = await Task.WhenAll(Read(),Read());
            Assert.All(concurrent, row => { Assert.Equal(scheduleId, row.Id); Assert.Equal(1, row.PublishedVersion); });
            var batchId = await service.SimulateAsync(new("F01","A",stub.Product.Id,today,today.AddDays(30),12,scheduleId), "early", actor, "test", ct);
            var pallet = await db.Set<FactoryPallet>().SingleAsync(x => x.ProductionBatchId == batchId);
            pallet.Status="Dispatched"; pallet.DestinationWarehouseId=stub.WarehouseA; await db.SaveChangesAsync();
            await service.AcknowledgeReceiptAsync(new(pallet.Id,Guid.NewGuid(),stub.WarehouseA,DateTimeOffset.UtcNow),ct);
            var rows = await service.DeliverySupplyAsync(today,ct);
            Assert.Equal(12,Assert.Single(rows).ReceivedQuantity);
            Assert.Equal(8,rows.Sum(x=>x.Quantity));
            await Assert.ThrowsAsync<FactoryException>(()=>service.SimulateAsync(new("F01","A",stub.Product.Id,today,today.AddDays(30),9,scheduleId),"over",actor,"test",ct));
            stub.Publish(first with { CartonCount = 30 });
            await service.SimulateAsync(new("F01","A",stub.Product.Id,today,today.AddDays(30),9,scheduleId),"released",actor,"test",ct);
            Assert.Equal(21,Assert.Single((await service.SchedulesAsync("day",today.AddDays(1),ct)).Products).ProducedQuantity);
            var moved = stub.Line(today.AddDays(1),scheduleId,stub.WarehouseB,30);
            stub.Publish(moved);
            rows = await service.DeliverySupplyAsync(today,ct);
            Assert.Equal(18, rows.Single(x => x.DestinationWarehouseId == stub.WarehouseB).Quantity);
            Assert.Equal(12, rows.Single(x => x.DestinationWarehouseId == stub.WarehouseA).ReceivedQuantity);
            Assert.Equal("Cancelled", rows.Single(x => x.DestinationWarehouseId == stub.WarehouseA).Status);
            stub.Schedule = new([], []);
            Assert.All(await service.DeliverySupplyAsync(today, ct), x => Assert.Equal(0, x.Quantity));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private static FactoryDbContext Database() => new(new DbContextOptionsBuilder<FactoryDbContext>().UseNpgsql(new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_FACTORY_TEST_POSTGRES")) { Database = "fscm_coordination_" + Guid.NewGuid().ToString("N")[..8] }.ConnectionString).Options);
}
public class CoordinationGateway : DispatchProxy
{
    public FscmProduct Product { get; } = new(Guid.NewGuid(), "SKU001", "Sữa", "Published", 720);
    public Guid WarehouseA { get; } = Guid.NewGuid(); public Guid WarehouseB { get; } = Guid.NewGuid();
    public PublishedSchedule Schedule { get; set; } = new([], []);
    public PublishedScheduleLine Line(DateOnly day, Guid planId, Guid warehouse, int quantity) =>
        new(day, Product.Id, Product.Sku, Product.Name, warehouse, warehouse == WarehouseA ? "A" : "B",
            "Kho", quantity, planId, Guid.NewGuid(), day, day.AddDays(1));
    public void Publish(params PublishedScheduleLine[] lines) =>
        Schedule = new(lines.Select(x => new DateOnly(x.Date.Year, x.Date.Month, 1)).Distinct().ToArray(), lines);
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        nameof(IFscmGateway.ProductAsync) => Task.FromResult(Product),
        nameof(IFscmGateway.ActiveProductionSchedulesAsync) => Task.FromResult(Schedule),
        nameof(IFscmGateway.WarehouseAsync) => Task.FromResult(new FscmWarehouse((Guid)args![0]!, "WH", "Warehouse", true)),
        _ => throw new InvalidOperationException("Unexpected call " + method?.Name)
    };
}
