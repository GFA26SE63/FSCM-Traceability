using System.Reflection;
using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Fscm.Traceability.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

public sealed class ProductionActualsReportTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void ValidateRange_allows_366_day_leap_year_and_rejects_367_days()
    {
        FactoryReportService.ValidateRange(new(2028, 1, 1), new(2028, 12, 31));
        Assert.Throws<FactoryException>(() => FactoryReportService.ValidateRange(new(2028, 1, 1), new(2029, 1, 1)));
        Assert.Throws<FactoryException>(() => FactoryReportService.ValidateRange(new(2028, 2, 2), new(2028, 2, 1)));
    }

    [Fact]
    public void Received_physical_counts_include_same_pallet_supplements_and_exclude_missing_cartons()
    {
        var palletScheduled = Guid.NewGuid();
        var palletSupplementSource = Guid.NewGuid();
        var warehouse = Guid.NewGuid();
        var product = Guid.NewGuid();
        var day = new DateOnly(2028, 2, 29);

        var inspection = ReceiptInspection.Normalize(["C1", "C2", "C3"], [
            new("C1", "Accepted", null, null),
            new("C2", "Damaged", "Móp thùng", "Q1"),
            new("C3", "Missing", "Thiếu khi nhận", null)
        ]);
        var pallets = new FactoryReportService.ReceivedPalletSnapshot[]
        {
            new(palletScheduled, day, "A", product, "SKU01", "Sữa", warehouse, inspection),
            new(palletSupplementSource, day, "A", product, "SKU01", "Sữa", warehouse, null),
        };
        var cartons = new FactoryReportService.ReceivedCartonSnapshot[]
        {
            new(palletScheduled, "C1", true),
            new(palletScheduled, "C2", false), // Marked supplemental on carton
            new(palletScheduled, "C3", true),
            new(palletSupplementSource, "C4", false), // Cross-pallet replacement batch/pallet
        };
        var supplements = new FactoryReportService.SamePalletSupplementSnapshot[]
        {
            // C3 arrived late on the original pallet -> counted once on palletScheduled.
            new(palletScheduled, ["C3"]),
        };

        var counts = FactoryReportService.AggregateReceivedByWarehouse(pallets, cartons, supplements);
        var key = (day, "A", product, warehouse);
        Assert.Equal(2, counts[key].Scheduled);    // C1 (Accepted) + C3 (late same-pallet supplement)
        Assert.Equal(2, counts[key].Supplemental); // C2 (Damaged, supplemental carton) + C4 (replacement pallet)
    }

    [PostgresFact]
    public async Task ProductionActualsAsync_aggregates_scheduled_supplemental_and_warehouse_receipts_and_guards_366_days()
    {
        await using var db = Database();
        try
        {
            await db.Database.MigrateAsync();
            var gateway = DispatchProxy.Create<IFscmGateway, CoordinationGateway>();
            var stub = (CoordinationGateway)(object)gateway;
            var clock = new FixedClock(new(2028, 3, 1, 3, 0, 0, TimeSpan.Zero)); // 10:00+07 on 01/03/2028
            var service = new ProductionService(db, gateway, clock,
                new FactorySkuMasterService(db, gateway, new ConfigurationBuilder().Build(), clock));
            var reports = new FactoryReportService(db);
            var ct = CancellationToken.None;
            var actor = Guid.NewGuid();
            var day1 = new DateOnly(2028, 2, 10);
            var day2 = day1.AddDays(1);

            await service.UpsertPackagingSpecAsync(new(stub.Product.Id, 1), actor, "test", ct);
            var scheduleId = Guid.NewGuid();
            stub.Publish(stub.Line(day1, scheduleId, stub.WarehouseA, 10));

            // b1: 5 scheduled on Line A; b2: 5 scheduled + 1 supplemental on Line A (Packed)
            var b1 = await service.SimulateAsync(new("F01", "A", stub.Product.Id, day1, day1.AddDays(30), 5, scheduleId), "b1", actor, "test", ct);
            await service.SimulateAsync(new("F01", "A", stub.Product.Id, day1, day1.AddDays(30), 6, scheduleId,
                SupplementalCartonCount: 1, SupplementReason: "reserve"), "b2", actor, "test", ct);
            // b3: 2 supplemental only on Line B (Dispatched in transit)
            var b3 = await service.SimulateAsync(new("F01", "B", stub.Product.Id, day1, day1.AddDays(30), 2, scheduleId,
                SupplementalCartonCount: 2, SupplementReason: "reserve", SupplementReference: "RES-1"), "b3", actor, "test", ct);
            // b4: 4 unscheduled free-form cartons on Line B on day2 (Packed)
            await service.SimulateAsync(new("F01", "B", stub.Product.Id, day2, day2.AddDays(30), 4), "b4", actor, "test", ct);

            var p1 = await db.Set<FactoryPallet>().SingleAsync(x => x.ProductionBatchId == b1);
            p1.Status = "Dispatched";
            p1.DestinationWarehouseId = stub.WarehouseA;
            p1.DispatchedAt = clock.GetUtcNow();
            var p3 = await db.Set<FactoryPallet>().SingleAsync(x => x.ProductionBatchId == b3);
            p3.Status = "Dispatched";
            p3.DestinationWarehouseId = stub.WarehouseA;
            p3.DispatchedAt = clock.GetUtcNow();
            await db.SaveChangesAsync();

            var c1 = await db.Set<FactoryCarton>().Where(x => x.PalletId == p1.Id).OrderBy(x => x.Sequence).Select(x => x.Code).ToArrayAsync();
            var receiptId = Guid.NewGuid();
            await service.AcknowledgeReceiptAsync(new(p1.Id, receiptId, stub.WarehouseA, clock.GetUtcNow(),
                ReceiptInspection.Normalize(c1, c1.Select((code, idx) =>
                    new ReceiptCartonInspection(code, idx == 0 ? "Missing" : "Accepted", idx == 0 ? "missing" : null, null)).ToArray())), ct);

            // Before late arrival: 4 received at WarehouseA on Line A, 5 dispatched
            var initial = await reports.ProductionActualsAsync(new(2028, 1, 1), new(2028, 12, 31), ct);
            var whA1 = Assert.Single(initial.Warehouses, x => x.ProductionLine == "A" && x.DestinationWarehouseId == stub.WarehouseA);
            Assert.Equal(5, whA1.DispatchedScheduledCartons);
            Assert.Equal(4, whA1.ReceivedScheduledCartons);

            // Late same-pallet arrival restores missing carton to 5
            await service.AcknowledgeReceiptSupplementAsync(new(Guid.NewGuid(), "SUP-1", receiptId, p1.Id, p1.Id,
                stub.WarehouseA, [c1[0]], [c1[0]], clock.GetUtcNow()), ct);

            var leapYear = await reports.ProductionActualsAsync(new(2028, 1, 1), new(2028, 12, 31), ct);
            Assert.Equal(3, leapYear.Lines.Length);
            Assert.Equal(17, leapYear.Lines.Sum(x => x.ScheduledCartons + x.SupplementalCartons));

            var lineA = Assert.Single(leapYear.Lines, x => x.ProductionDate == day1 && x.ProductionLine == "A");
            Assert.Equal(10, lineA.ScheduledCartons);
            Assert.Equal(1, lineA.SupplementalCartons);
            Assert.Equal(6, lineA.PackedCartons);
            Assert.Equal(0, lineA.DispatchedCartons);
            Assert.Equal(5, lineA.ReceivedCartons);
            Assert.Equal(11, lineA.PackedCartons + lineA.DispatchedCartons + lineA.ReceivedCartons);

            var lineB1 = Assert.Single(leapYear.Lines, x => x.ProductionDate == day1 && x.ProductionLine == "B");
            Assert.Equal(0, lineB1.ScheduledCartons);
            Assert.Equal(2, lineB1.SupplementalCartons);
            Assert.Equal(2, lineB1.DispatchedCartons);

            var lineB2 = Assert.Single(leapYear.Lines, x => x.ProductionDate == day2 && x.ProductionLine == "B");
            Assert.Equal(0, lineB2.ScheduledCartons);
            Assert.Equal(4, lineB2.SupplementalCartons);
            Assert.Equal(4, lineB2.PackedCartons);

            var whA = Assert.Single(leapYear.Warehouses, x => x.ProductionLine == "A" && x.DestinationWarehouseId == stub.WarehouseA);
            Assert.Equal(5, whA.DispatchedScheduledCartons);
            Assert.Equal(0, whA.DispatchedSupplementalCartons);
            Assert.Equal(5, whA.ReceivedScheduledCartons);
            Assert.Equal(0, whA.ReceivedSupplementalCartons);

            var whB = Assert.Single(leapYear.Warehouses, x => x.ProductionLine == "B" && x.DestinationWarehouseId == stub.WarehouseA);
            Assert.Equal(0, whB.DispatchedScheduledCartons);
            Assert.Equal(2, whB.DispatchedSupplementalCartons);
            Assert.Equal(0, whB.ReceivedScheduledCartons);
            Assert.Equal(0, whB.ReceivedSupplementalCartons);

            await Assert.ThrowsAsync<FactoryException>(() =>
                reports.ProductionActualsAsync(new(2028, 1, 1), new(2029, 1, 1), ct));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private static FactoryDbContext Database() => new(new DbContextOptionsBuilder<FactoryDbContext>()
        .UseNpgsql(new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_FACTORY_TEST_POSTGRES"))
        { Database = "fscm_actuals_" + Guid.NewGuid().ToString("N")[..8] }.ConnectionString).Options);
}
