using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Fscm.Traceability.Data;
using Fscm.Traceability.Models;
using Fscm.Traceability.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Fscm.Traceability;

public sealed class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Configuration.AddJsonFile("appsettings.Local.json", true).AddEnvironmentVariables();
        builder.Services.AddDbContext<FactoryDbContext>((sp, options) => options.UseNpgsql(
            sp.GetRequiredService<IConfiguration>().GetConnectionString("TraceabilityConnection")
                ?? throw new InvalidOperationException("Set ConnectionStrings__TraceabilityConnection."), npgsql => npgsql.EnableRetryOnFailure()));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<PublishedScheduleCheckpoint>();
        builder.Services.AddSingleton<PublishedScheduleCache>();
        builder.Services.AddScoped<ProductionService>();
        builder.Services.AddScoped<FactorySkuMasterService>();
        builder.Services.AddScoped<FactorySkuSyncScheduleService>();
        builder.Services.AddScoped<FactorySkuSyncHistory>();
        builder.Services.AddHostedService<FactorySkuMasterSyncWorker>();
        builder.Services.AddScoped<FactoryReportService>();
        builder.Services.AddHttpClient<IFscmGateway, FscmGateway>((sp, http) => {
            http.BaseAddress = new Uri(sp.GetRequiredService<IConfiguration>()["Fscm:BaseUrl"] ?? throw new InvalidOperationException("Set Fscm__BaseUrl."));
            http.Timeout = TimeSpan.FromSeconds(20);
        });
        builder.Services.AddScoped<FactorySessionEvents>();
        var protection = builder.Services.AddDataProtection().SetApplicationName("FSCM.Traceability.Standalone");
        if (builder.Configuration["DataProtection:KeyPath"] is { Length: > 0 } keyPath)
            protection.PersistKeysToFileSystem(new DirectoryInfo(keyPath));
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options => {
            options.Cookie.Name = "fscm_factory_session";
            options.Cookie.HttpOnly = true; options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = false;
            options.EventsType = typeof(FactorySessionEvents);
        });
        builder.Services.AddAuthorization(options => options.AddPolicy("FactoryAdmin", p => p.RequireAuthenticatedUser().RequireRole("Admin")));
        builder.Services.AddRateLimiter(options => options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })));
        var app = builder.Build();
        if (args.Contains("--list-migrations"))
        {
            await using var scope = app.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<FactoryDbContext>().Database;
            var pending = (await database.GetPendingMigrationsAsync()).ToArray();
            Console.WriteLine($"Pending Traceability migrations: {pending.Length}");
            foreach (var migration in pending) Console.WriteLine(migration);
            return;
        }
        if (args.Contains("--migrate"))
        {
            await MigrateFactoryDatabaseAsync(app.Services);
            Console.WriteLine("TRACEABILITY MIGRATION OK"); return;
        }
        if (!app.Configuration.GetValue<bool>("Database:SkipAutoMigrate"))
            await MigrateFactoryDatabaseAsync(app.Services);
        app.Use(async (context, next) => {
            try
            {
                if (context.Request.Path.StartsWithSegments("/api") && !context.Request.Path.StartsWithSegments("/api/integration") &&
                    (HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsDelete(context.Request.Method)) && context.Request.Headers["X-Requested-With"] != "Traceability")
                { context.Response.StatusCode = 400; await context.Response.WriteAsJsonAsync(new { message = "Thiếu xác nhận yêu cầu từ giao diện traceability." }); return; }
                await next();
            }
            catch (FactoryException error)
            {
                context.Response.StatusCode = error.Status;
                await context.Response.WriteAsJsonAsync(new { message = error.Message, currentShelfLifeHours = error.CurrentShelfLifeHours });
            }
            catch (HttpRequestException) { context.Response.StatusCode = 503; await context.Response.WriteAsJsonAsync(new { message = "Không kết nối được FSCM. Thử lại sau." }); }
            catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested) { context.Response.StatusCode = 503; await context.Response.WriteAsJsonAsync(new { message = "Dịch vụ FSCM phản hồi quá thời gian chờ." }); }
        });
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = file =>
            {
                if (file.File.Name is "app.js" or "production.js" or "transport.js" or "reports.js" or "schedules.js" or "schedules.css" or "index.html")
                    file.Context.Response.Headers.CacheControl = "no-cache";
            }
        });
        app.UseRateLimiter(); app.UseAuthentication(); app.UseAuthorization();
        app.MapGet("/health", () => Results.Ok(new { service = "FSCM.Traceability", status = "running" }));
        app.MapGet("/health/ready", async (FactoryDbContext db, CancellationToken ct) =>
            await db.Database.CanConnectAsync(ct) ? Results.Ok(new { status = "ready" }) : Results.StatusCode(503));
        app.MapPost("/api/session/login", async (LoginRequest request, HttpContext context, IFscmGateway gateway, CancellationToken ct) => {
            var session = await gateway.LoginAsync(request, ct);
            if (session.User.Role != "Admin") return Results.Json(new { message = "Chỉ Admin được vận hành nhà máy." }, statusCode: 403);
            var properties = new AuthenticationProperties(); FactorySessionEvents.Store(properties, session);
            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, FactorySessionEvents.Principal(session.User), properties);
            return Results.Ok(session.User);
        }).RequireRateLimiting("login");
        var admin = app.MapGroup("/api").RequireAuthorization("FactoryAdmin");
        var offline = FactoryOfflineAccess.Metadata;
        admin.MapGet("/session", (HttpContext c) => new { name = c.User.Identity!.Name, email = c.User.FindFirstValue(ClaimTypes.Email), role = c.User.FindFirstValue(ClaimTypes.Role), offline = FactoryOfflineAccess.IsOffline(c) }).WithMetadata(offline);
        admin.MapPost("/session/logout", async (HttpContext c) => { await c.SignOutAsync(); return Results.NoContent(); }).WithMetadata(offline);
        admin.MapPost("/session/password/verify", async (VerifyFactoryPasswordRequest request, HttpContext c, IFscmGateway gateway, CancellationToken ct) =>
        {
            await gateway.VerifyPasswordAsync(request, await Token(c), ct);
            return Results.NoContent();
        });
        admin.MapPost("/session/password", async (ChangeFactoryPasswordRequest request, HttpContext c, IFscmGateway gateway, CancellationToken ct) =>
        {
            var session = await gateway.ChangePasswordAsync(request, await Token(c), ct);
            var properties = new AuthenticationProperties();
            FactorySessionEvents.Store(properties, session);
            await c.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, FactorySessionEvents.Principal(session.User), properties);
            return Results.NoContent();
        });
        admin.MapGet("/catalog/products", async (HttpContext c, FactorySkuMasterService master, CancellationToken ct) =>
            await master.ProductsAsync(await Token(c), FactoryOfflineAccess.IsOffline(c), ct)).WithMetadata(offline);
        admin.MapGet("/catalog/warehouses", async (HttpContext c, IFscmGateway gateway, CancellationToken ct) => await gateway.WarehousesAsync(await Token(c), ct));
        admin.MapGet("/replenishments", (IFscmGateway gateway, CancellationToken ct) => gateway.ReplenishmentsAsync(ct));
        admin.MapPost("/replenishments/{id:guid}/start", (Guid id, IFscmGateway gateway, CancellationToken ct) =>
            gateway.StartReplenishmentAsync(id, ct));
        admin.MapPost("/replenishments/{id:guid}/complete", async (Guid id, CompleteReplenishment request, FactoryDbContext db,
            IFscmGateway gateway, CancellationToken ct) =>
        {
            var bid = request.FactoryBatchCode?.Trim();
            if (string.IsNullOrEmpty(bid)) throw new FactoryException(400, "Cần chọn lô sản xuất cho yêu cầu bù.");
            var item = (await gateway.ReplenishmentsAsync(ct)).FirstOrDefault(row => row.Id == id)
                ?? throw FactoryException.NotFound("Không tìm thấy yêu cầu sản xuất bù đang mở.");
            if (!await db.Set<FactoryProductionBatch>().AnyAsync(batch => batch.Code == bid && batch.Sku == item.Sku, ct))
                throw new FactoryException(400, "Lô không tồn tại tại nhà máy hoặc không cùng SKU với yêu cầu bù.");
            return await gateway.CompleteReplenishmentAsync(id, bid, ct);
        });
        admin.MapGet("/reports/dispatches", (DateOnly from, DateOnly to, Guid? warehouseId, FactoryReportService reports, CancellationToken ct) =>
            reports.DispatchesAsync(from, to, warehouseId, ct));
        admin.MapGet("/reports/production", (DateOnly from, DateOnly to, string? line, FactoryReportService reports, CancellationToken ct) =>
            reports.ProductionAsync(from, to, line, ct));
        admin.MapGet("/standards", (ProductionService service, CancellationToken ct) => service.GetStandardsAsync(ct)).WithMetadata(offline);
        admin.MapGet("/transport", (ProductionService service, CancellationToken ct) => service.TransportCatalogAsync(ct));
        admin.MapPost("/transport/vehicles", (SaveFactoryVehicle request, HttpContext c, ProductionService service, CancellationToken ct) =>
            service.SaveVehicleAsync(null, request, Guid.Parse(c.User.FindFirstValue(ClaimTypes.NameIdentifier)!), ct));
        admin.MapPost("/transport/vehicles/{id:guid}", (Guid id, SaveFactoryVehicle request, HttpContext c, ProductionService service, CancellationToken ct) =>
            service.SaveVehicleAsync(id, request, Guid.Parse(c.User.FindFirstValue(ClaimTypes.NameIdentifier)!), ct));
        admin.MapPost("/transport/drivers", (SaveFactoryDriver request, HttpContext c, ProductionService service, CancellationToken ct) =>
            service.SaveDriverAsync(null, request, Guid.Parse(c.User.FindFirstValue(ClaimTypes.NameIdentifier)!), ct));
        admin.MapPost("/transport/drivers/{id:guid}", (Guid id, SaveFactoryDriver request, HttpContext c, ProductionService service, CancellationToken ct) =>
            service.SaveDriverAsync(id, request, Guid.Parse(c.User.FindFirstValue(ClaimTypes.NameIdentifier)!), ct));
        admin.MapDelete("/transport/vehicles/{id:guid}", async (Guid id, ProductionService service, CancellationToken ct) =>
        { await service.DeleteVehicleAsync(id, ct); return Results.NoContent(); });
        admin.MapDelete("/transport/drivers/{id:guid}", async (Guid id, ProductionService service, CancellationToken ct) =>
        { await service.DeleteDriverAsync(id, ct); return Results.NoContent(); });
        admin.MapGet("/catalog/sync-schedule", (FactorySkuSyncScheduleService service, CancellationToken ct) => service.GetAsync(ct)).WithMetadata(offline);
        admin.MapPost("/catalog/sync-schedule", (SaveSkuSyncSchedule request, FactorySkuSyncScheduleService service, CancellationToken ct) =>
            service.SaveAsync(request, ct));
        admin.MapGet("/catalog/sync-history", (FactorySkuSyncHistory service, CancellationToken ct, int page = 1) =>
            service.PageAsync(page, ct)).WithMetadata(offline);
        admin.MapPost("/catalog/sync-history/{id:guid}/retry", (Guid id, FactorySkuSyncHistory service, CancellationToken ct) =>
            service.RetryAsync(id, ct));
        admin.MapPost("/standards/packaging", async (UpsertPackagingSpecRequest request, HttpContext c, ProductionService service, CancellationToken ct) =>
            await service.UpsertPackagingSpecAsync(request, Guid.Parse(c.User.FindFirstValue(ClaimTypes.NameIdentifier)!), await Token(c), ct));
        admin.MapDelete("/standards/packaging/{productId:guid}", async (Guid productId, ProductionService service, CancellationToken ct) =>
            { await service.DeletePackagingSpecAsync(productId, ct); return Results.NoContent(); });
        admin.MapPost("/standards/lines", (SaveProductionLineRequest request, ProductionService service, CancellationToken ct) =>
            service.SaveProductionLineAsync(null, request, ct));
        admin.MapPost("/standards/lines/{code}", (string code, SaveProductionLineRequest request, ProductionService service, CancellationToken ct) =>
            service.SaveProductionLineAsync(code, request, ct));
        admin.MapDelete("/standards/lines/{code}", async (string code, ProductionService service, CancellationToken ct) =>
        { await service.DeleteProductionLineAsync(code, ct); return Results.NoContent(); });
        admin.MapPost("/standards/line-skus", async (SetLineSkusRequest request, HttpContext c, ProductionService service, CancellationToken ct) =>
            await service.SetLineSkusAsync(request, Guid.Parse(c.User.FindFirstValue(ClaimTypes.NameIdentifier)!), await Token(c), ct));
        admin.MapGet("/production-schedules", (string period, DateOnly date, ProductionService service, CancellationToken ct) =>
            service.SchedulesAsync(period, date, ct));
        admin.MapGet("/production-schedules/available", (Guid productId, bool? includeCompleted, ProductionService service, CancellationToken ct) =>
            service.AvailableSchedulesAsync(productId, ct, includeCompleted ?? false));
        admin.MapGet("/production-schedules/calendar", (DateOnly month, ProductionService service, CancellationToken ct) =>
            service.SchedulesAsync("month", month, ct));
        admin.MapGet("/batches", (ProductionService service, CancellationToken ct) => service.ListAsync(ct)).WithMetadata(offline);
        admin.MapGet("/batches/paged", (ProductionService service, CancellationToken ct,
            int page = 1, int pageSize = 10, string? search = null, string? line = null, bool oldestFirst = false) =>
            service.ListPageAsync(page, pageSize, search, line, oldestFirst, ct)).WithMetadata(offline);
        admin.MapGet("/batches/{id:guid}", (Guid id, ProductionService service, CancellationToken ct) => service.DetailAsync(id, ct)).WithMetadata(offline);
        admin.MapGet("/batches/{id:guid}/mapping", (Guid id, ProductionService service, CancellationToken ct,
            string level = "cartons", string? pallet = null, string? carton = null, string? search = null, int page = 1, int pageSize = 50) =>
            service.MappingAsync(id, level, pallet, carton, search, page, pageSize, ct)).WithMetadata(offline);
        admin.MapPost("/batches/simulate", async (SimulateProductionRequest request, HttpContext c, ProductionService service, CancellationToken ct) =>
            new { id = await service.SimulateAsync(request, c.Request.Headers["Idempotency-Key"].ToString(),
                Guid.Parse(c.User.FindFirstValue(ClaimTypes.NameIdentifier)!), await Token(c), ct, FactoryOfflineAccess.IsOffline(c)) }).WithMetadata(offline);
        admin.MapPost("/batches/{id:guid}/dispatch", async (Guid id, DispatchRequest request, HttpContext c, ProductionService service, CancellationToken ct) =>
            new { id = await service.DispatchAsync(id, request.DestinationWarehouseId, await Token(c), ct, request.PalletIds,
                request.VehicleId, request.DriverId, request.Note) });
        admin.MapGet("/cartons/ready", (ProductionService service, CancellationToken ct) => service.ReadyCartonsAsync(ct));
        admin.MapGet("/pallets/ready", (ProductionService service, CancellationToken ct) => service.ReadyPalletsAsync(ct));
        admin.MapPost("/dispatches", async (CreateDispatchNoteRequest request, HttpContext c, ProductionService service, CancellationToken ct) =>
            await service.CreateDispatchNoteAsync(request, Guid.Parse(c.User.FindFirstValue(ClaimTypes.NameIdentifier)!), c.User.Identity?.Name ?? "Admin", await Token(c), ct));
        admin.MapGet("/dispatches", (ProductionService service, CancellationToken ct) => service.ListDispatchNotesAsync(ct));
        admin.MapGet("/dispatches/paged", (ProductionService service, CancellationToken ct, string? search, string? status, int page = 1, int pageSize = 10, bool oldestFirst = false) =>
            service.PageDispatchNotesAsync(search, status, page, pageSize, ct, oldestFirst));
        admin.MapGet("/dispatches/{id:guid}", (Guid id, ProductionService service, CancellationToken ct) => service.DispatchNoteDetailAsync(id, ct));
        admin.MapGet("/dispatches/{id:guid}/replacements", async (Guid id, HttpContext c, ProductionService service, CancellationToken ct) =>
            await service.ReplacementOverviewAsync(id, await Token(c), ct));
        admin.MapGet("/dispatches/{id:guid}/print", async (Guid id, ProductionService service, CancellationToken ct) =>
            Results.Content(FactoryLabels.DispatchNote(await service.DispatchNoteDetailAsync(id, ct)), "text/html; charset=utf-8"));
        // Whole-batch QR sheet (batch + pallets, optionally cartons). Admin UI only; not part of the FSCM integration API.
        admin.MapGet("/batches/{id:guid}/labels", async (Guid id, ProductionService service, CancellationToken ct, bool cartons = false) =>
            Results.Content(FactoryLabels.Batch(await service.BatchLabelsAsync(id, cartons, ct)), "text/html; charset=utf-8")).WithMetadata(offline);
        admin.MapGet("/pallets/{code}/manifest", (string code, ProductionService service, CancellationToken ct) => service.ManifestAsync(code, ct));
        admin.MapGet("/pallets/{code}/labels", async (string code, ProductionService service, CancellationToken ct) => Results.Content(FactoryLabels.Pallet(await service.ManifestAsync(code, ct)), "text/html; charset=utf-8")).WithMetadata(offline);
        admin.MapGet("/cartons/{code}/labels", async (string code, ProductionService service, CancellationToken ct) => Results.Content(FactoryLabels.Carton(await service.TraceAsync(code, ct)), "text/html; charset=utf-8")).WithMetadata(offline);
        admin.MapGet("/cartons/{code}/unit-labels", async (string code, ProductionService service, CancellationToken ct) => Results.Content(FactoryLabels.Units(await service.TraceAsync(code, ct)), "text/html; charset=utf-8")).WithMetadata(offline);
        admin.MapGet("/trace", (string code, ProductionService service, CancellationToken ct) => service.TraceAsync(code, ct));
        var integration = app.MapGroup("/api/integration").AddEndpointFilter(async (context, next) => {
            var secret = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>()["Integration:ApiKey"];
            var supplied = context.HttpContext.Request.Headers["X-Traceability-Key"].ToString();
            if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32 || !CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(secret)), SHA256.HashData(Encoding.UTF8.GetBytes(supplied)))) return Results.Unauthorized();
            return await next(context);
        });
        integration.MapGet("/pallets/{code}/manifest", (string code, ProductionService service, CancellationToken ct) => service.ManifestAsync(code, ct));
        integration.MapGet("/receipts/{id:guid}/replacement-dispatches", (Guid id, ProductionService service, CancellationToken ct) =>
            service.ReplacementDispatchesAsync(id, ct));
        // Share only the production constraints. Keep the factory's audit and user fields private.
        integration.MapGet("/planning-standards", async (ProductionService service, CancellationToken ct) =>
        {
            var standards = await service.GetStandardsAsync(ct);
            return new
            {
                packedProducts = standards.PackagingSpecs.Where(s => s.UnitsPerCarton > 0).Select(s => s.ProductId),
                lines = standards.Lines.Select(line => new
                {
                    code = line.Code,
                    productIds = standards.LineRules.Where(r => r.ProductionLine == line.Code).Select(r => r.ProductId)
                })
            };
        });
        integration.MapPost("/production-supply/changes", ProductionSupplySync.ChangesAsync);
        integration.MapGet("/production-supply", (DateOnly from, ProductionService service, CancellationToken ct) =>
            service.DeliverySupplyAsync(from, ct));
        integration.MapGet("/dispatches", ([Microsoft.AspNetCore.Mvc.FromQuery] Guid[] warehouseIds,
            ProductionService service, CancellationToken ct) => service.DispatchedAsync(warehouseIds, ct));
        integration.MapGet("/pallets/dispatch-info", ([Microsoft.AspNetCore.Mvc.FromQuery] Guid[] palletIds,
            ProductionService service, CancellationToken ct) => service.PalletDispatchInfoAsync(palletIds, ct));
        integration.MapGet("/trace", (string code, ProductionService service, CancellationToken ct) => service.TraceAsync(code, ct));
        integration.MapPost("/receipts", async (ReceiptAcknowledgement receipt, ProductionService service, CancellationToken ct) =>
            new { id = await service.AcknowledgeReceiptAsync(receipt, ct), receipt.ReceiptInspectionJson });
        integration.MapGet("/production-actuals", (DateOnly from, DateOnly to, FactoryReportService reports, CancellationToken ct) =>
            reports.ProductionActualsAsync(from, to, ct));
        integration.MapPost("/receipt-supplements", async (ReceiptSupplementAcknowledgement receipt, ProductionService service, CancellationToken ct) =>
            new { id = await service.AcknowledgeReceiptSupplementAsync(receipt, ct) });
        IResult AppShell(HttpContext context)
        {
            context.Response.Headers.CacheControl = "no-cache";
            return Results.File(Path.Combine(app.Environment.WebRootPath, "index.html"), "text/html");
        }
        app.MapGet("/production", AppShell).WithMetadata(offline);
        app.MapGet("/production-schedules", AppShell);
        app.MapGet("/production-replenishments", AppShell);
        app.MapGet("/issuance", AppShell);
        app.MapGet("/traceability", AppShell);
        app.MapGet("/master-data", AppShell);
        app.MapGet("/master-data/transport", AppShell);
        app.MapGet("/master-data/synchronization", AppShell);
        app.MapGet("/reports", AppShell);
        await app.RunAsync();
    }

    private static async Task MigrateFactoryDatabaseAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<FactoryDbContext>().Database;
        await database.MigrateAsync();
    }

    private static async Task<string> Token(HttpContext context) => (await context.AuthenticateAsync()).Properties?.GetTokenValue("access_token") ?? "";
}
