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
            var historicPallet = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FACTORY_PALLET" ("Id","ProductionBatchId","Code","Status","Version")
                VALUES ({historicPallet},{historicBatch},'PAL-LEGACY','Packed',1);
                INSERT INTO "FACTORY_CARTON" ("Id","PalletId","Code","Sequence")
                VALUES ({Guid.NewGuid()},{historicPallet},'CID-LEGACY',1);
                """);
            await db.Database.MigrateAsync();
            var batch = await db.Set<FactoryProductionBatch>().SingleAsync(x => x.Id == historicBatch);
            Assert.Equal(oldId, batch.ProductionScheduleId);
            Assert.Equal(0, batch.SupplementalCartonCount);
            Assert.Null(batch.SupplementReason);
            Assert.False((await db.Set<FactoryCarton>().SingleAsync(x => x.Code == "CID-LEGACY")).IsSupplemental);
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

    [PostgresFact]
    public async Task One_mixed_lot_preserves_the_schedule_and_separate_production_works_before_and_after_completion()
    {
        await using var db = Database();
        try
        {
            await db.Database.MigrateAsync();
            var (service, stub) = CoordinationService(db);
            var ct = CancellationToken.None;
            var actor = Guid.NewGuid();
            var today = ProductionService.VietnamDate(DateTimeOffset.UtcNow);
            await service.UpsertPackagingSpecAsync(new(stub.Product.Id, 12), actor, "test", ct);
            var line = stub.Line(today, Guid.NewGuid(), stub.WarehouseA, 20);
            stub.Publish(line);
            async Task<ScheduledProduct> Day() => Assert.Single((await service.SchedulesAsync("day", today, ct)).Products);
            var day = await Day();
            Assert.Equal(line.ScheduleId, day.ProductionScheduleId);
            Assert.Equal(1, day.PublishedVersion);
            var mixed = new SimulateProductionRequest("F01", "A", stub.Product.Id, today, today.AddDays(30), 25,
                day.ProductionScheduleId, 5, "replacement", " PNK-01 ", day.PublishedVersion);
            Task<Guid> Issue(SimulateProductionRequest request, string key) => service.SimulateAsync(request, key, actor, "test", ct);
            var separate = mixed with { CartonCount = 5, SupplementReason = "reserve", SupplementReference = null };
            await Issue(separate, "before");
            Assert.Equal(20, (await Day()).RemainingQuantity);
            Assert.Equal(409, (await Assert.ThrowsAsync<FactoryException>(() =>
                Issue(mixed with { SupplementalCartonCount = 6 }, "wrong-split"))).Status);
            await Assert.ThrowsAsync<FactoryException>(() => Issue(mixed with {
                ProductionScheduleId = null, SupplementalCartonCount = null, SupplementReason = null, SupplementReference = null
            }, "no-reason"));
            await Assert.ThrowsAsync<FactoryException>(() => Issue(mixed with {
                CartonCount = 5000, SupplementalCartonCount = 4980
            }, "too-many-units"));
            var id = await Issue(mixed, "mixed");
            Assert.Equal(id, await Issue(mixed, "mixed"));
            await Assert.ThrowsAsync<FactoryException>(() => Issue(mixed with { SupplementReason = "reserve" }, "mixed"));
            Assert.Equal(409, (await Assert.ThrowsAsync<FactoryException>(() => Issue(mixed, "stale-split"))).Status);
            var detail = await service.DetailAsync(id, ct);
            Assert.Equal(25, detail.CartonCount);
            Assert.Equal(300, detail.UnitCount);
            Assert.Equal(5, detail.Batch.SupplementalCartonCount);
            Assert.Equal("replacement", detail.Batch.SupplementReason);
            Assert.Equal("PNK-01", detail.Batch.SupplementReference);
            var pallet = Assert.Single(detail.Pallets).Pallet;
            var cartons = await db.Set<FactoryCarton>().Where(c => c.PalletId == pallet.Id).OrderBy(c => c.Sequence).ToArrayAsync();
            Assert.All(cartons.Take(20), c => Assert.False(c.IsSupplemental));
            Assert.All(cartons.Skip(20), c => Assert.True(c.IsSupplemental));

            var ready = Assert.Single(await service.ReadyCartonsAsync(ct), row => row.BatchId == id);
            Assert.Equal(25, ready.CartonCount);
            Assert.Equal(5, ready.SupplementalCartonCount);
            var mapped = await service.MappingAsync(id, "cartons", null, null, null, 1, 25, ct);
            var extraCodes = mapped.Items.Where(row => row.IsSupplemental).Select(row => row.CartonCode).ToArray();
            Assert.Equal(25, mapped.TotalCount);
            Assert.Equal(cartons.Skip(20).Select(c => c.Code), extraCodes);
            var serials = await service.MappingQuery(id, "units", null, null, null).Where(row => row.IsSupplemental).ToArrayAsync(ct);
            Assert.Equal(60, serials.Select(row => row.UnitCode).Distinct().Count());
            Assert.All(extraCodes, code => Assert.Equal(12, serials.Count(row => row.CartonCode == code)));

            Assert.Empty(await service.AvailableSchedulesAsync(stub.Product.Id, ct));
            Assert.Equal(10, Assert.Single(await service.AvailableSchedulesAsync(stub.Product.Id, ct, includeCompleted: true)).SupplementalQuantity);
            await Issue(separate with { ProductionScheduleId = null }, "after");
            day = await Day();
            Assert.Equal(20, day.CartonCount);
            Assert.Equal(20, day.ProducedQuantity);
            Assert.Equal(0, day.RemainingQuantity);
            Assert.Equal(15, day.SupplementalQuantity);
            Assert.Equal(20, Assert.Single(await service.DeliverySupplyAsync(today, ct)).Quantity);
            Assert.Equal(3, await db.Set<FactoryProductionBatch>().CountAsync());

            var otherDay = today.Day == 1 ? today.AddDays(1) : today.AddDays(-1);
            stub.Publish(line with { CartonCount = 18 }, stub.Line(otherDay, Guid.NewGuid(), stub.WarehouseA, 7));
            Assert.Equal(409, (await Assert.ThrowsAsync<FactoryException>(() => Issue(separate, "stale-version"))).Status);
            var month = Assert.Single((await service.SchedulesAsync("month", today, ct)).Products);
            Assert.Null(month.ProductionScheduleId);
            Assert.Null(month.PublishedVersion);
            Assert.Equal(15, month.SupplementalQuantity);
            Assert.Equal(7, month.RemainingQuantity);
            stub.Publish();
            Assert.Equal(409, (await Assert.ThrowsAsync<FactoryException>(() => Issue(separate, "withdrawn"))).Status);
            Assert.Equal(id, await Issue(mixed, "mixed"));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [PostgresFact]
    public async Task Split_cartons_do_not_consume_supply_until_a_missing_carton_is_actually_replaced()
    {
        await using var db = Database();
        try
        {
            await db.Database.MigrateAsync();
            var (service, stub) = CoordinationService(db);
            var ct = CancellationToken.None;
            var actor = Guid.NewGuid();
            var today = ProductionService.VietnamDate(DateTimeOffset.UtcNow);
            await service.UpsertPackagingSpecAsync(new(stub.Product.Id, 1), actor, "test", ct);
            var first = stub.Line(today.AddDays(-1), Guid.NewGuid(), stub.WarehouseA, 4);
            var second = stub.Line(today, Guid.NewGuid(), stub.WarehouseA, 8);
            stub.Publish(first, second);
            var vehicle = await service.SaveVehicleAsync(null, new("59C-123.45", "Xe tải", 100), actor, ct);
            var driver = await service.SaveDriverAsync(null, new("TX01", "Nguyễn Văn A", "0901234567", "GPLX01"), actor, ct);
            var mixed = new SimulateProductionRequest("F01", "A", stub.Product.Id, today, today.AddDays(30), 6, first.ScheduleId, 2, "reserve");
            var id = await service.SimulateAsync(mixed, "late", actor, "test", ct);
            var stock = await db.Set<FactoryPallet>().SingleAsync();
            var issue = new CreateDispatchNoteRequest(stub.WarehouseA, VehicleId: vehicle.Id, DriverId: driver.Id,
                CartonLines: [new(id, 5)], RequestId: Guid.NewGuid());
            var original = await service.CreateDispatchNoteAsync(issue, actor, "Admin", "test", ct);
            var sent = await db.Set<FactoryPallet>().SingleAsync(p => p.DispatchNoteId == original.Id);
            var cartons = await db.Set<FactoryCarton>().Where(c => c.PalletId == sent.Id).OrderBy(c => c.Sequence).ToArrayAsync();
            Assert.Equal(1, cartons.Count(c => c.IsSupplemental));
            var originalReceipt = Guid.NewGuid();
            await service.AcknowledgeReceiptAsync(new(sent.Id, originalReceipt, stub.WarehouseA, DateTimeOffset.UtcNow,
                ReceiptInspection.Normalize(cartons.Select(c => c.Code), [
                    new(cartons[0].Code, "Missing", "thiếu", null), new(cartons[1].Code, "Damaged", "hỏng", "Q"),
                    new(cartons[2].Code, "Missing", "thiếu", null), new(cartons[3].Code, "Accepted", null, null),
                    new(cartons[4].Code, "Accepted", null, null)])), ct);
            async Task<ScheduledProduct> Day() => Assert.Single((await service.SchedulesAsync("day", first.Date, ct)).Products);
            var day = await Day();
            Assert.Equal(4, day.ProducedQuantity);
            Assert.Equal(2, day.SupplementalQuantity);
            Assert.Equal(4, day.DispatchedQuantity);
            Assert.Equal(2, day.ReceivedQuantity);

            // Xuất bù từ lô trộn của lịch khác chỉ lấy hai CID bổ sung, không đụng tám thùng kế hoạch.
            var covered = new[] { cartons[0].Code, cartons[1].Code };
            string[] outstanding = [.. covered, cartons[2].Code];
            stub.Shortages = [new(sent.Code, [cartons[0].Code, cartons[2].Code], [], "PNK-1", "Posted", outstanding, outstanding)];
            var replacement = mixed with { ProductionScheduleId = second.ScheduleId, CartonCount = 10, SupplementReason = "replacement" };
            var other = await service.SimulateAsync(replacement, "replacement", actor, "test", ct);
            var manual = await service.SimulateAsync(new("F01", "A", stub.Product.Id, today.AddDays(-2), today.AddDays(28), 1),
                "manual", actor, "test", ct);
            var request = issue with { OriginalDispatchId = original.Id, OriginalLineId = sent.Id,
                RequestId = Guid.NewGuid(), CartonLines = [new(other, 2), new(manual, 1)] };
            await Assert.ThrowsAsync<FactoryException>(() => service.CreateDispatchNoteAsync(
                request with { CartonLines = [new(other, 4)] }, actor, "Admin", "test", ct));
            var dispatch = await service.CreateDispatchNoteAsync(request, actor, "Admin", "test", ct);
            Assert.Equal(dispatch.Id, (await service.CreateDispatchNoteAsync(request, actor, "Admin", "test", ct)).Id);
            var replaced = await db.Set<FactoryPallet>().SingleAsync(x => x.DispatchNoteId == dispatch.Id && x.ProductionBatchId == other);
            var received = await db.Set<FactoryCarton>().Where(x => x.PalletId == replaced.Id).ToArrayAsync();
            Assert.Equal(2, received.Length);
            Assert.All(received, x => Assert.True(x.IsSupplemental));
            var codes = received.Select(c => c.Code).ToArray();
            var newReceipt = Guid.NewGuid();
            await service.AcknowledgeReceiptAsync(new(replaced.Id, newReceipt, stub.WarehouseA, DateTimeOffset.UtcNow,
                ReceiptInspection.Normalize(codes, codes.Select(c => new ReceiptCartonInspection(c, "Accepted", null, null)).ToArray())), ct);
            Assert.Equal(2, (await Day()).ReceivedQuantity);
            var ack = new ReceiptSupplementAcknowledgement(newReceipt, "SUP-1", originalReceipt, sent.Id, replaced.Id,
                stub.WarehouseA, covered, codes, DateTimeOffset.UtcNow);
            await service.AcknowledgeReceiptSupplementAsync(ack, ct);
            await service.AcknowledgeReceiptSupplementAsync(ack, ct);
            Assert.Equal(3, (await Day()).ReceivedQuantity);
            // Thùng thủ công không có lịch riêng. Kho xác nhận bù thì lịch gốc đủ.
            var manualPallet = await db.Set<FactoryPallet>().SingleAsync(x => x.DispatchNoteId == dispatch.Id && x.ProductionBatchId == manual);
            var manualCode = (await db.Set<FactoryCarton>().SingleAsync(x => x.PalletId == manualPallet.Id)).Code;
            var manualReceipt = Guid.NewGuid();
            await service.AcknowledgeReceiptAsync(new(manualPallet.Id, manualReceipt, stub.WarehouseA, DateTimeOffset.UtcNow,
                ReceiptInspection.Normalize([manualCode], [new(manualCode, "Accepted", null, null)])), ct);
            await service.AcknowledgeReceiptSupplementAsync(new(manualReceipt, "SUP-2", originalReceipt, sent.Id, manualPallet.Id,
                stub.WarehouseA, [cartons[2].Code], [manualCode], DateTimeOffset.UtcNow), ct);
            Assert.Equal(4, (await Day()).ReceivedQuantity);
            var supply = await service.DeliverySupplyAsync(today, ct);
            Assert.Equal(0, supply.Single(x => x.Id == first.DistributionId).Quantity);
            Assert.Equal(8, supply.Single(x => x.Id == second.DistributionId).Quantity);
            Assert.Equal(0, supply.Single(x => x.Id == second.DistributionId).ReceivedQuantity);
            Assert.Equal(1, await db.Set<FactoryCarton>().CountAsync(x => x.PalletId == stock.Id));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private static (ProductionService, CoordinationGateway) CoordinationService(FactoryDbContext db)
    {
        var gateway = DispatchProxy.Create<IFscmGateway, CoordinationGateway>();
        return (new ProductionService(db, gateway, TimeProvider.System,
            new FactorySkuMasterService(db, gateway, new ConfigurationBuilder().Build(), TimeProvider.System)), (CoordinationGateway)(object)gateway);
    }

    private static FactoryDbContext Database() => new(new DbContextOptionsBuilder<FactoryDbContext>().UseNpgsql(new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_FACTORY_TEST_POSTGRES")) { Database = "fscm_coordination_" + Guid.NewGuid().ToString("N")[..8] }.ConnectionString).Options);
}
public class CoordinationGateway : DispatchProxy
{
    public FscmProduct Product { get; } = new(Guid.NewGuid(), "SKU001", "Sữa", "Published", 720);
    public WarehouseShortage[] Shortages { get; set; } = [];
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
        nameof(IFscmGateway.HeldProductionIdsAsync) => Task.FromResult(Array.Empty<Guid>()),
        nameof(IFscmGateway.ReceiptShortagesAsync) => Task.FromResult(Shortages),
        nameof(IFscmGateway.WarehouseAsync) => Task.FromResult(new FscmWarehouse((Guid)args![0]!, "WH", "Warehouse", true)),
        _ => throw new InvalidOperationException("Unexpected call " + method?.Name)
    };
}
