using System.Reflection;
using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Fscm.Traceability.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

public sealed class ProductionScheduleCalendarTests
{
    [PostgresFact]
    public async Task Month_includes_only_plans_overlapping_it_across_all_periods()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_FACTORY_TEST_POSTGRES"))
        {
            Database = "fscm_factory_schedule_" + Guid.NewGuid().ToString("N")[..8]
        };
        await using var db = new FactoryDbContext(new DbContextOptionsBuilder<FactoryDbContext>()
            .UseNpgsql(connection.ConnectionString).Options);
        try
        {
            await db.Database.MigrateAsync();
            var gateway = DispatchProxy.Create<IFscmGateway, TransportGateway>();
            var service = new ProductionService(db, gateway, TimeProvider.System,
                new FactorySkuMasterService(db, gateway, new ConfigurationBuilder().Build(), TimeProvider.System));
            var included = new[]
            {
                Plan("year", new(2026, 1, 1)),
                Plan("week", new(2026, 11, 30)),
                Plan("month", new(2026, 12, 1)),
                Plan("day", new(2026, 12, 31))
            };
            db.AddRange(included);
            db.AddRange(Plan("year", new(2025, 1, 1)), Plan("week", new(2026, 11, 23)),
                Plan("month", new(2026, 11, 1)), Plan("day", new(2026, 11, 30)),
                Plan("day", new(2027, 1, 1)), Plan("week", new(2027, 1, 4)));
            await db.SaveChangesAsync();

            var results = await service.ScheduleCalendarAsync(new(2026, 12, 15), CancellationToken.None);
            Assert.Equal(included.Select(plan => plan.Id), results.Select(plan => plan.Id));
            Assert.All(results, plan => Assert.Equal(40, plan.CartonCount));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static FactoryProductionSchedule Plan(string period, DateOnly start) => new()
    {
        Id = Guid.NewGuid(), Period = period, StartDate = start, ProductId = Guid.NewGuid(),
        Sku = "SKU001", ProductName = "Demo", BatchCount = 2, CartonsPerBatch = 20,
        UpdatedByUserId = Guid.NewGuid(), UpdatedAt = DateTimeOffset.UtcNow
    };
}
