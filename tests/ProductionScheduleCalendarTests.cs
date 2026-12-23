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
            var earlyWeek = Legacy("week", new(2028, 1, 31));
            var earlyDay = Legacy("day", day.AddDays(-2));
            var zeroDay = Legacy("day", day.AddDays(-1));
            var lateWeek = Legacy("week", day.AddDays(-1));
            var fullMonth = Legacy("month", new(2028, 2, 1));
            var fullYear = Legacy("year", new(2028, 1, 1));
            db.AddRange(existing, unrelated, emptyMonth, fullYear, earlyWeek, earlyDay, zeroDay, lateWeek, fullMonth);
            await db.SaveChangesAsync();

            var schedule = Guid.NewGuid();
            stub.Publish(stub.Line(day, schedule, stub.WarehouseA, 10), stub.Line(day, schedule, stub.WarehouseB, 20),
                stub.Line(day.AddDays(1), Guid.NewGuid(), stub.WarehouseA, 3),
                stub.Line(day.AddDays(10), Guid.NewGuid(), stub.WarehouseB, 4));
            stub.Schedule = stub.Schedule with
            {
                Months = [..stub.Schedule.Months, emptyMonth.StartDate],
                PartialMonths = new() { [fullMonth.StartDate] = [zeroDay.StartDate, day] }
            };
            var partialSupply = await service.DeliverySupplyAsync(day, default);
            foreach (var legacy in new[] { earlyWeek, earlyDay })
                Assert.Equal(100, partialSupply.Single(x => x.Id == legacy.Id).Quantity);
            foreach (var legacy in new[] { zeroDay, lateWeek, fullMonth, fullYear })
                Assert.Equal("Cancelled", partialSupply.Single(x => x.Id == legacy.Id).Status);

            stub.Schedule = stub.Schedule with { PartialMonths = null };
            var month = await service.SchedulesAsync("month", day, default);
            Assert.Equal(day, month.To);
            Assert.Equal(30, month.CartonCount);
            Assert.Equal(1, Assert.Single(month.Days).SkuCount);
            Assert.Null(Assert.Single(month.Products).UnitsPerCarton);
            var february = Assert.Single(Assert.Single(month.Products).Buckets);
            Assert.Equal((day.AddDays(-1), day, 30L), (february.From, february.To, february.CartonCount));
            Assert.Equal(2, february.Destinations.Length);
            Assert.Empty(Assert.Single((await service.SchedulesAsync("day", day, default)).Products).Buckets);
            var week = await service.SchedulesAsync("week", day, default);
            Assert.Equal(DayOfWeek.Monday, week.From.DayOfWeek);
            Assert.Equal(33, week.CartonCount);
            var daily = Assert.Single(week.Products).Buckets;
            Assert.Equal(2, daily.Length);
            Assert.Equal((day, day, 30L), (daily[0].From, daily[0].To, daily[0].CartonCount));
            Assert.Equal((day.AddDays(1), day.AddDays(1), 3L), (daily[1].From, daily[1].To, daily[1].CartonCount));
            var year = await service.SchedulesAsync("year", day, default);
            Assert.Equal(37, year.CartonCount);
            var monthly = Assert.Single(year.Products).Buckets;
            Assert.Equal(2, monthly.Length);
            Assert.Equal((new DateOnly(2028, 2, 1), day, 30L), (monthly[0].From, monthly[0].To, monthly[0].CartonCount));
            Assert.Equal((day.AddDays(1), new DateOnly(2028, 3, 31), 7L), (monthly[1].From, monthly[1].To, monthly[1].CartonCount));
            var rows = await service.DeliverySupplyAsync(day, default);
            Assert.Equal(137, rows.Sum(x => x.Quantity));
            Assert.Equal(100, rows.Single(x => x.Id == unrelated.Id).Quantity);
            Assert.Equal(0, rows.Single(x => x.Id == emptyMonth.Id).Quantity);
            Assert.Equal(30, rows.Where(x => x.PlanId == existing.Id).Sum(x => x.Quantity));
            Assert.Equal(0, rows.Single(x => x.Id == existing.Id).Quantity);
            Assert.Equal(rows.Length, rows.Select(x => x.Id).Distinct().Count());

            // March 1 is Wednesday. Sum repeated destinations through Sunday and
            // keep Monday in a separate bucket, even when the feed is out of order.
            var first = new DateOnly(2028, 3, 1);
            var sunday = first.AddDays(4);
            var sundayPlan = Guid.NewGuid();
            stub.Publish(stub.Line(sunday.AddDays(1), Guid.NewGuid(), stub.WarehouseA, 13),
                stub.Line(sunday, sundayPlan, stub.WarehouseB, 7),
                stub.Line(first, Guid.NewGuid(), stub.WarehouseA, 3),
                stub.Line(sunday, sundayPlan, stub.WarehouseA, 2),
                stub.Line(first, Guid.NewGuid(), stub.WarehouseA, 8) with { ProductId = Guid.NewGuid(), Sku = "SKU002" });
            var march = await service.SchedulesAsync("month", sunday, default);
            Assert.Equal(33, march.CartonCount);
            var original = Assert.Single(march.Products, p => p.ProductId == stub.Product.Id);
            Assert.Equal(2, original.Buckets.Length);
            var firstWeek = original.Buckets[0];
            Assert.Equal((first, sunday, 12L), (firstWeek.From, firstWeek.To, firstWeek.CartonCount));
            Assert.Equal(5, Assert.Single(firstWeek.Destinations, w => w.WarehouseId == stub.WarehouseA).CartonCount);
            Assert.Equal(7, Assert.Single(firstWeek.Destinations, w => w.WarehouseId == stub.WarehouseB).CartonCount);
            var secondWeek = original.Buckets[1];
            Assert.Equal((sunday.AddDays(1), sunday.AddDays(7), 13L), (secondWeek.From, secondWeek.To, secondWeek.CartonCount));
            foreach (var product in march.Products)
            {
                Assert.Equal(product.CartonCount, product.Buckets.Sum(b => b.CartonCount));
                Assert.All(product.Buckets, b => Assert.Equal(b.CartonCount, b.Destinations.Sum(w => w.CartonCount)));
                foreach (var warehouse in product.Warehouses)
                    Assert.Equal(warehouse.CartonCount, product.Buckets.SelectMany(b => b.Destinations)
                        .Where(w => w.WarehouseId == warehouse.WarehouseId).Sum(w => w.CartonCount));
            }
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
