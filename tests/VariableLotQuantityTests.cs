using System.Reflection;
using System.Text.Json;
using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Fscm.Traceability.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Npgsql;

public sealed class VariableLotQuantityTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Retired_quantity_inputs_are_rejected_instead_of_silently_creating_a_different_quantity()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SimulateProductionRequest>(
            """{"factoryCode":"F01","productionLine":"A","productId":"11111111-1111-1111-1111-111111111111","productionDate":"2026-12-11","expirationDate":"2027-01-10","cartonCount":25,"batchCount":2}""", Json));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UpsertPackagingSpecRequest>(
            """{"productId":"11111111-1111-1111-1111-111111111111","unitsPerCarton":12,"cartonsPerBatch":20}""", Json));
    }

    [Fact]
    public void Legacy_replays_keep_the_same_request_hash_input()
    {
        var actor = Guid.NewGuid();
        var date = new DateOnly(2026, 12, 17);
        var data = new SimulateProductionRequest("F01", "A", Guid.NewGuid(), date, date.AddDays(30), 5);
        var legacy = new { data.FactoryCode, data.ProductionLine, data.ProductId, data.ProductionDate,
            data.ExpirationDate, data.CartonCount, data.ProductionScheduleId };
        Assert.Equal(JsonSerializer.Serialize(new { actor, data = legacy }), JsonSerializer.Serialize(new { actor, data }));
    }

    [Fact]
    public void Supplemental_quantity_and_reason_must_be_consistent()
    {
        var today = new DateOnly(2026, 12, 17);
        var request = new SimulateProductionRequest("F01", "A", Guid.NewGuid(), today, today.AddDays(30), 25,
            Guid.NewGuid(), 5, "replacement", "PNK-01", 1);
        ProductionService.Validate(request, today);
        foreach (var invalid in new[]
        {
            request with { SupplementalCartonCount = -1 },
            request with { SupplementalCartonCount = 26 },
            request with { SupplementalCartonCount = 0 },
            request with { SupplementReason = null },
            request with { SupplementReason = "other" },
            request with { SupplementReference = "<b>PNK</b>" },
            request with { SupplementReference = "A\nB" },
            request with { SupplementReference = new string('a', 121) },
            request with { CartonCount = 10000 }
        })
            Assert.Equal(400, Assert.Throws<FactoryException>(() => ProductionService.Validate(invalid, today)).Status);
    }

    [PostgresFact]
    public async Task Units_only_packaging_creates_one_lot_with_exact_cartons_and_preserves_replay_and_limits()
    {
        await using var db = Database();
        try
        {
            await db.Database.MigrateAsync();
            var (service, gateway) = Service(db);
            var actor = Guid.NewGuid();
            var ct = CancellationToken.None;
            var spec = await service.UpsertPackagingSpecAsync(new(gateway.Product.Id, 12), actor, "test", ct);
            Assert.Equal(12, spec.UnitsPerCarton);
            var today = ProductionService.VietnamDate(DateTimeOffset.UtcNow);
            var request = JsonSerializer.Deserialize<SimulateProductionRequest>(JsonSerializer.Serialize(new {
                factoryCode = "F01", productionLine = "A", productId = gateway.Product.Id,
                productionDate = today, expirationDate = today.AddDays(30), cartonCount = 25
            }), Json)!;
            var id = await service.SimulateAsync(request, "first", actor, "test", ct);
            Assert.Equal(id, await service.SimulateAsync(request, "first", actor, "test", ct));
            Assert.Equal(1, await db.Set<FactoryProductionBatch>().CountAsync());
            Assert.Equal(25, await db.Set<FactoryCarton>().CountAsync());
            Assert.Equal(300, await db.Set<FactoryProductUnit>().CountAsync());
            await Assert.ThrowsAsync<FactoryException>(() => service.SimulateAsync(request with { CartonCount = 26 }, "first", actor, "test", ct));
            await Assert.ThrowsAsync<FactoryException>(() => service.SimulateAsync(request with { CartonCount = 0 }, "zero", actor, "test", ct));
            await Assert.ThrowsAsync<FactoryException>(() => service.SimulateAsync(request with { CartonCount = 5000 }, "large", actor, "test", ct));
            await Assert.ThrowsAsync<FactoryException>(() => service.SimulateAsync(
                request with { SupplementalCartonCount = 25, SupplementReason = "reserve" }, "no-plan", actor, "test", ct));
            await service.UpsertPackagingSpecAsync(new(gateway.Product.Id, 24), actor, "test", ct);
            var next = await service.SimulateAsync(request with { CartonCount = 5 }, "second", actor, "test", ct);
            Assert.NotEqual(id, next);
            Assert.Equal(2, await db.Set<FactoryProductionBatch>().CountAsync());
            Assert.Equal(30, await db.Set<FactoryCarton>().CountAsync());
            Assert.Equal(420, await db.Set<FactoryProductUnit>().CountAsync());
            Assert.Equal(12, (await db.Set<FactoryProductionBatch>().SingleAsync(x => x.Id == id)).UnitsPerCarton);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    [PostgresFact]
    public async Task Schedule_migration_preserves_the_previous_total_carton_quantity()
    {
        await using var db = Database();
        try
        {
            await db.GetService<IMigrator>().MigrateAsync("20261207134847_AddFactoryCartonProduction");
            var id = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FACTORY_PRODUCTION_SCHEDULE" ("Id","Period","StartDate","ProductId","Sku","ProductName","BatchCount","CartonsPerBatch","UpdatedByUserId","UpdatedAt")
                VALUES ({id},'month',{new DateOnly(2026,12,1)},{Guid.NewGuid()},'SKU001','Historic',2,20,{Guid.NewGuid()},{DateTimeOffset.UtcNow})
                """);
            await db.Database.MigrateAsync();
            Assert.Equal(40, (await db.Set<FactoryProductionSchedule>().SingleAsync(x => x.Id == id)).CartonCount);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "FACTORY_PRODUCTION_SCHEDULE" SET "CartonCount" = 25 WHERE "Id" = {id}
                """);
            await db.GetService<IMigrator>().MigrateAsync("20261207134847_AddFactoryCartonProduction");
            await db.Database.MigrateAsync();
            db.ChangeTracker.Clear();
            Assert.Equal(25, (await db.Set<FactoryProductionSchedule>().SingleAsync(x => x.Id == id)).CartonCount);
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }

    private static FactoryDbContext Database()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_FACTORY_TEST_POSTGRES"))
        { Database = "fscm_variable_lot_" + Guid.NewGuid().ToString("N")[..8] };
        return new(new DbContextOptionsBuilder<FactoryDbContext>().UseNpgsql(connection.ConnectionString).Options);
    }

    private static (ProductionService, ProductionGateway) Service(FactoryDbContext db)
    {
        var gateway = DispatchProxy.Create<IFscmGateway, ProductionGateway>();
        return (new(db, gateway, TimeProvider.System,
            new FactorySkuMasterService(db, gateway, new ConfigurationBuilder().Build(), TimeProvider.System)), (ProductionGateway)(object)gateway);
    }
}

public class ProductionGateway : DispatchProxy
{
    public FscmProduct Product { get; } = new(Guid.NewGuid(), "SKU001", "Sữa", "Published", 720);
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        nameof(IFscmGateway.ProductAsync) => Task.FromResult(Product),
        nameof(IFscmGateway.ActiveProductionSchedulesAsync) => Task.FromResult(new PublishedSchedule([], [])),
        _ => throw new InvalidOperationException("Unexpected FSCM call: " + method?.Name)
    };
}
