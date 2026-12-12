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
    public async Task Drafts_release_only_on_versioned_publish_and_keep_cancelled_source_tombstones()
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
            var a = new ProductionDistribution(Guid.NewGuid(), stub.WarehouseA, 60, today, today.AddDays(1));
            var b = new ProductionDistribution(Guid.NewGuid(), stub.WarehouseB, 40, today, today.AddDays(2));
            var request = new SaveProductionSchedule("day", today, stub.Product.Id, 100, Distributions: [a,b]);
            var plan = await service.SaveScheduleAsync(request, actor, "test", ct);
            Assert.Empty(await service.DeliverySupplyAsync(today, ct));
            plan = await service.PublishScheduleAsync(plan.Id, new(plan.Version), actor, "test", ct);
            Assert.Equal(100, (await service.DeliverySupplyAsync(today, ct)).Sum(x => x.Quantity));
            await Assert.ThrowsAsync<FactoryException>(() => service.PublishScheduleAsync(plan.Id, new(plan.Version - 1), actor, "test", ct));
            var publishedVersion = plan.PublishedVersion;
            plan = await service.SaveScheduleAsync(request with { CartonCount = 60, Distributions = [a], ExpectedVersion = plan.Version }, actor, "test", ct);
            Assert.Equal("PendingChanges", plan.Status);
            Assert.Equal(100, (await service.DeliverySupplyAsync(today, ct)).Sum(x => x.Quantity));
            Assert.All(await service.DeliverySupplyAsync(today, ct), row => Assert.Equal(publishedVersion, row.Version));
            plan = await service.PublishScheduleAsync(plan.Id, new(plan.Version), actor, "test", ct);
            var rows = await service.DeliverySupplyAsync(today.AddDays(30), ct);
            Assert.Equal(60, rows.Sum(x => x.Quantity));
            Assert.Equal("Cancelled", rows.Single(x => x.Id == b.Id).Status);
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
            var receiptRow = (await service.DeliverySupplyAsync(today, ct)).Single(x => x.Id == a.Id);
            Assert.Equal(9, receiptRow.ReceivedQuantity); Assert.Equal(51, receiptRow.Quantity);
            var receipt = (await db.Set<FactoryPallet>().AsNoTracking().SingleAsync()).ReceiptDocumentId!.Value;
            var supplement = new ReceiptSupplementAcknowledgement(Guid.NewGuid(), "SUP-1", receipt, pallet.Id, pallet.Id,
                stub.WarehouseA, [cartons[0].Code], [cartons[0].Code], DateTimeOffset.UtcNow);
            await service.AcknowledgeReceiptSupplementAsync(supplement, ct);
            await service.AcknowledgeReceiptSupplementAsync(supplement, ct);
            receiptRow = (await service.DeliverySupplyAsync(today, ct)).Single(x => x.Id == a.Id);
            Assert.Equal(10, receiptRow.ReceivedQuantity); Assert.Equal(50, receiptRow.Quantity);

            plan = await service.CancelScheduleAsync(plan.Id, new(plan.Version), actor, ct);
            Assert.All(await service.DeliverySupplyAsync(today, ct), x => { Assert.Equal("Cancelled", x.Status); Assert.Equal(0, x.Quantity); });
            Assert.Equal(10, (await service.SchedulesAsync("day", today, ct)).Single().ProducedQuantity);
            await Assert.ThrowsAsync<FactoryException>(() => service.SaveScheduleAsync(request with { Distributions = [a with { Quantity = 101 }], ExpectedVersion = plan.Version }, actor, "test", ct));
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
    public async Task Concurrent_publication_has_one_winner_and_early_production_uses_released_capacity()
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
            var first = new ProductionDistribution(Guid.NewGuid(), stub.WarehouseA, 5, today.AddDays(1), today.AddDays(2));
            var second = new ProductionDistribution(Guid.NewGuid(), stub.WarehouseA, 10, today.AddDays(1), today.AddDays(3));
            var request = new SaveProductionSchedule("day", today.AddDays(1), stub.Product.Id, 20, Distributions: [second,first]);
            var plan = await service.SaveScheduleAsync(request, actor, "test", ct);
            var expected = plan.Version;
            await Assert.ThrowsAsync<FactoryException>(() => service.SimulateAsync(new("F01","A",stub.Product.Id,today,today.AddDays(30),1,plan.Id), "draft", actor, "test", ct));
            async Task<bool> Publish()
            {
                await using var other = new FactoryDbContext(new DbContextOptionsBuilder<FactoryDbContext>().UseNpgsql(db.Database.GetConnectionString()).Options);
                try { await Service(other).PublishScheduleAsync(plan.Id, new(expected), actor, "test", ct); return true; }
                catch (FactoryException) { return false; }
            }
            Assert.Single(await Task.WhenAll(Publish(),Publish()), x => x);
            var batchId = await service.SimulateAsync(new("F01","A",stub.Product.Id,today,today.AddDays(30),12,plan.Id), "early", actor, "test", ct);
            var pallet = await db.Set<FactoryPallet>().SingleAsync(x => x.ProductionBatchId == batchId);
            pallet.Status="Dispatched"; pallet.DestinationWarehouseId=stub.WarehouseA; await db.SaveChangesAsync();
            await service.AcknowledgeReceiptAsync(new(pallet.Id,Guid.NewGuid(),stub.WarehouseA,DateTimeOffset.UtcNow),ct);
            var rows = await service.DeliverySupplyAsync(today,ct);
            Assert.Equal(5,rows.Single(x=>x.Id==first.Id).ReceivedQuantity);
            Assert.Equal(7,rows.Single(x=>x.Id==second.Id).ReceivedQuantity);
            Assert.Equal(3,rows.Sum(x=>x.Quantity));
            await Assert.ThrowsAsync<FactoryException>(()=>service.SimulateAsync(new("F01","A",stub.Product.Id,today,today.AddDays(30),9,plan.Id),"over",actor,"test",ct));
            plan = (await service.SchedulesAsync("day",today.AddDays(1),ct)).Single();
            plan = await service.SaveScheduleAsync(request with { CartonCount=30, ExpectedVersion=plan.Version },actor,"test",ct);
            await Assert.ThrowsAsync<FactoryException>(()=>service.SimulateAsync(new("F01","A",stub.Product.Id,today,today.AddDays(30),9,plan.Id),"unreleased",actor,"test",ct));
            await service.PublishScheduleAsync(plan.Id,new(plan.Version),actor,"test",ct);
            await service.SimulateAsync(new("F01","A",stub.Product.Id,today,today.AddDays(30),9,plan.Id),"released",actor,"test",ct);
            plan = (await service.SchedulesAsync("day",today.AddDays(1),ct)).Single();
            Assert.Equal(21,plan.ProducedQuantity);
            // Moving a received allocation cannot recreate the same finished production as future supply at another warehouse.
            var moved = new ProductionDistribution(Guid.NewGuid(),stub.WarehouseB,30,today.AddDays(1),today.AddDays(3));
            plan = await service.SaveScheduleAsync(request with { CartonCount=30, Distributions=[moved], ExpectedVersion=plan.Version },actor,"test",ct);
            await Assert.ThrowsAsync<FactoryException>(()=>service.PublishScheduleAsync(plan.Id,new(plan.Version),actor,"test",ct));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private static FactoryDbContext Database() => new(new DbContextOptionsBuilder<FactoryDbContext>().UseNpgsql(new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_FACTORY_TEST_POSTGRES")) { Database = "fscm_coordination_" + Guid.NewGuid().ToString("N")[..8] }.ConnectionString).Options);
}
public class CoordinationGateway : DispatchProxy
{
    public FscmProduct Product { get; } = new(Guid.NewGuid(), "SKU001", "Sữa", "Published", 720);
    public Guid WarehouseA { get; } = Guid.NewGuid(); public Guid WarehouseB { get; } = Guid.NewGuid();
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        nameof(IFscmGateway.ProductAsync) => Task.FromResult(Product),
        nameof(IFscmGateway.WarehouseAsync) => Task.FromResult(new FscmWarehouse((Guid)args![0]!, "WH", "Warehouse", true)),
        _ => throw new InvalidOperationException("Unexpected call " + method?.Name)
    };
}
