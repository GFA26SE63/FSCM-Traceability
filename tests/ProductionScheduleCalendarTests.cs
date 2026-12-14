using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Fscm.Traceability.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

public sealed class ProductionScheduleCalendarTests
{
    private const string Key = "test-integration-key-not-in-production";

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task Active_schedule_uses_only_the_service_key(HttpStatusCode status)
    {
        using var client = new HttpClient(new Handler(status)) { BaseAddress = new Uri("https://fscm.test/") };
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Integration:ApiKey"] = Key }).Build();
        var gateway = new FscmGateway(client, config);
        if (status == HttpStatusCode.OK)
            Assert.Empty((await gateway.ActiveProductionSchedulesAsync(default)).Lines);
        else
            Assert.Equal(503, (await Assert.ThrowsAsync<FactoryException>(() => gateway.ActiveProductionSchedulesAsync(default))).Status);
    }

    private sealed class Handler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/v1/factory-traceability/production-schedules/active", request.RequestUri!.PathAndQuery);
            Assert.Equal(Key, Assert.Single(request.Headers.GetValues("X-Traceability-Key")));
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(status) { Content = JsonContent.Create(new { months = Array.Empty<DateOnly>(), lines = Array.Empty<object>() }) });
        }
    }

    [PostgresFact]
    public async Task Effective_daily_rows_roll_up_across_calendar_boundaries_and_retire_overlaps_once()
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
            var gateway = DispatchProxy.Create<IFscmGateway, CoordinationGateway>();
            var stub = (CoordinationGateway)(object)gateway;
            var service = new ProductionService(db, gateway, TimeProvider.System,
                new FactorySkuMasterService(db, gateway, new ConfigurationBuilder().Build(), TimeProvider.System));
            var day = new DateOnly(2028, 2, 29);
            FactoryProductionSchedule Legacy(string period, DateOnly start)
            {
                var id = Guid.NewGuid();
                return new() { Id = id, Period = period, StartDate = start, ProductId = stub.Product.Id,
                    Sku = stub.Product.Sku, ProductName = stub.Product.Name, CartonCount = 100,
                    PublishedCartonCount = 100, PublishedVersion = 1, Status = "Published",
                    ReleasedDistributions = [new(id, stub.WarehouseA, 100, start, start.AddDays(1))],
                    UpdatedByUserId = Guid.NewGuid(), UpdatedAt = DateTimeOffset.UtcNow };
            }
            var existing = Legacy("day", day);
            var unrelated = Legacy("month", new(2027, 12, 1));
            var emptyMonth = Legacy("month", new(2028, 4, 1));
            db.AddRange(existing, unrelated, emptyMonth, Legacy("year", new(2028, 1, 1)), Legacy("week", new(2028, 1, 31)));
            await db.SaveChangesAsync();

            var schedule = Guid.NewGuid();
            stub.Publish(stub.Line(day, schedule, stub.WarehouseA, 10), stub.Line(day, schedule, stub.WarehouseB, 20),
                stub.Line(day.AddDays(1), Guid.NewGuid(), stub.WarehouseA, 3),
                stub.Line(day.AddDays(10), Guid.NewGuid(), stub.WarehouseB, 4));
            stub.Schedule = stub.Schedule with { Months = [..stub.Schedule.Months, emptyMonth.StartDate] };
            var month = await service.SchedulesAsync("month", day, default);
            Assert.Equal(day, month.To);
            Assert.Equal(30, month.CartonCount);
            Assert.Equal(1, Assert.Single(month.Days).SkuCount);
            Assert.Null(Assert.Single(month.Products).UnitsPerCarton);
            var week = await service.SchedulesAsync("week", day, default);
            Assert.Equal(DayOfWeek.Monday, week.From.DayOfWeek);
            Assert.Equal(33, week.CartonCount);
            Assert.Equal(37, (await service.SchedulesAsync("year", day, default)).CartonCount);
            var rows = await service.DeliverySupplyAsync(day, default);
            Assert.Equal(137, rows.Sum(x => x.Quantity));
            Assert.Equal(100, rows.Single(x => x.Id == unrelated.Id).Quantity);
            Assert.Equal(0, rows.Single(x => x.Id == emptyMonth.Id).Quantity);
            Assert.Equal(30, rows.Where(x => x.PlanId == existing.Id).Sum(x => x.Quantity));
            Assert.Equal(0, rows.Single(x => x.Id == existing.Id).Quantity);
            Assert.Equal(rows.Length, rows.Select(x => x.Id).Distinct().Count());
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
