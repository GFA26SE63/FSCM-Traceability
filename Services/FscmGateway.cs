using System.Net;
using System.Net.Http.Headers;
using Fscm.Traceability.Models;

namespace Fscm.Traceability.Services;

public interface IFscmGateway
{
    Task<FscmSession> LoginAsync(LoginRequest request, CancellationToken ct);
    Task<FscmSession> RefreshAsync(string token, CancellationToken ct);
    Task VerifyPasswordAsync(VerifyFactoryPasswordRequest request, string accessToken, CancellationToken ct);
    Task<FscmSession> ChangePasswordAsync(ChangeFactoryPasswordRequest request, string accessToken, CancellationToken ct);
    Task<FscmUser> MeAsync(string accessToken, CancellationToken ct);
    Task<FscmProduct> ProductAsync(Guid id, string accessToken, CancellationToken ct);
    Task<FscmWarehouse> WarehouseAsync(Guid id, string accessToken, CancellationToken ct);
    Task<FscmProduct[]> ProductsAsync(string accessToken, CancellationToken ct);
    Task<FscmProduct[]> SkuMasterAsync(CancellationToken ct);
    Task<PublishedSchedule> ActiveProductionSchedulesAsync(CancellationToken ct);
    Task<FscmWarehouse[]> WarehousesAsync(string accessToken, CancellationToken ct);
    Task<Guid[]> HeldProductionIdsAsync(Guid[] batchIds, CancellationToken ct);
    Task<WarehouseShortage[]> ReceiptShortagesAsync(Guid receiptId, string accessToken, CancellationToken ct);
    Task<FactoryReplenishment[]> ReplenishmentsAsync(CancellationToken ct);
    Task<FactoryReplenishment> StartReplenishmentAsync(Guid id, CancellationToken ct);
    Task<FactoryReplenishment> CompleteReplenishmentAsync(Guid id, string factoryBatchCode, CancellationToken ct);
}

public sealed class FscmGateway(HttpClient http, IConfiguration configuration, PublishedScheduleCache? schedules = null) : IFscmGateway
{
    private async Task<T> Send<T>(HttpMethod method, string path, object? body, string? token, CancellationToken ct,
        string? notFoundMessage = null, string? integrationKey = null, int? timeoutSeconds = null, bool passwordRequest = false, Func<HttpResponseMessage, CancellationToken, Task<T>>? read = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (integrationKey is not null) request.Headers.Add("X-Traceability-Key", integrationKey);
        using var timeout = timeoutSeconds.HasValue ? CancellationTokenSource.CreateLinkedTokenSource(ct) : null;
        if (timeoutSeconds is int seconds) timeout!.CancelAfter(TimeSpan.FromSeconds(seconds));
        var requestToken = timeout?.Token ?? ct;
        try
        {
            using var response = await http.SendAsync(request, requestToken);
            if (response.StatusCode == HttpStatusCode.NotFound && notFoundMessage is not null)
                throw FactoryException.NotFound(notFoundMessage);
            if ((int)response.StatusCode >= 500)
                throw FactoryException.FscmUnavailable();
            if (passwordRequest && !response.IsSuccessStatusCode)
            {
                PasswordError? error = null;
                try { error = await response.Content.ReadFromJsonAsync<PasswordError>(requestToken); }
                catch (System.Text.Json.JsonException) { }
                var fallback = response.StatusCode == HttpStatusCode.BadRequest && path == "api/v1/auth/password/change/verify"
                    ? "Mật khẩu sai, vui lòng thử lại."
                    : "Yêu cầu đổi mật khẩu thất bại.";
                throw new FactoryException((int)response.StatusCode, error?.Detail ?? error?.Title ?? error?.Message ?? fallback);
            }
            if (!response.IsSuccessStatusCode)
                throw new FactoryException(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? (int)response.StatusCode : 502,
                    "FSCM từ chối yêu cầu. Kiểm tra tài khoản và kết nối FSCM.");
            if (read is not null) return await read(response, requestToken);
            return await response.Content.ReadFromJsonAsync<T>(requestToken) ?? throw new FactoryException(502, "FSCM trả dữ liệu không hợp lệ.");
        }
        catch (HttpRequestException) { throw FactoryException.FscmUnavailable(); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw FactoryException.FscmUnavailable(); }
    }
    public Task<FscmSession> LoginAsync(LoginRequest request, CancellationToken ct) => Send<FscmSession>(HttpMethod.Post, "api/v1/auth/login", request, null, ct);
    public Task<FscmSession> RefreshAsync(string token, CancellationToken ct) => Send<FscmSession>(HttpMethod.Post, "api/v1/auth/refresh", new { refreshToken = token }, null, ct);
    private sealed record PasswordError(string? Detail, string? Title, string? Message);
    public Task VerifyPasswordAsync(VerifyFactoryPasswordRequest request, string token, CancellationToken ct) =>
        Send<bool>(HttpMethod.Post, "api/v1/auth/password/change/verify", request, token, ct,
            passwordRequest: true, read: (_, _) => Task.FromResult(true));
    public Task<FscmSession> ChangePasswordAsync(ChangeFactoryPasswordRequest request, string token, CancellationToken ct) =>
        Send<FscmSession>(HttpMethod.Post, "api/v1/auth/password/change", request, token, ct, passwordRequest: true);
    public Task<FscmUser> MeAsync(string token, CancellationToken ct) => Send<FscmUser>(HttpMethod.Get, "api/v1/auth/me", null, token, ct, timeoutSeconds: 4);
    public Task<FscmProduct> ProductAsync(Guid id, string token, CancellationToken ct) =>
        Send<FscmProduct>(HttpMethod.Get, $"api/v1/products/{id}", null, token, ct, "Không tìm thấy sản phẩm trong FSCM.", timeoutSeconds: 4);
    public Task<FscmProduct[]> SkuMasterAsync(CancellationToken ct)
    {
        var key = configuration["Integration:ApiKey"];
        if (string.IsNullOrWhiteSpace(key) || key.Length < 32)
            throw new FactoryException(503, "Chưa cấu hình khóa đồng bộ danh mục SKU với FSCM.");
        return Send<FscmProduct[]>(HttpMethod.Get, "api/v1/factory-traceability/sku-master", null, null, ct, integrationKey: key);
    }
    public async Task<PublishedSchedule> ActiveProductionSchedulesAsync(CancellationToken ct)
    {
        var key = configuration["Integration:ApiKey"];
        if (string.IsNullOrWhiteSpace(key) || key.Length < 32)
            throw new FactoryException(503, "Chưa cấu hình khóa kết nối lịch sản xuất với FSCM.");
        try
        {
            if (schedules is not null && await schedules.LoadAsync(http, key, ct) is { } snapshot) return snapshot;
            return await Send<PublishedSchedule>(HttpMethod.Get,
                "api/v1/factory-traceability/production-schedules/active", null, null, ct, integrationKey: key);
        }
        catch (FactoryException error) when (error.Status is 401 or 403)
        {
            // A rejected service key is unrelated to the signed-in admin's session.
            throw new FactoryException(503, "FSCM từ chối khóa kết nối lịch sản xuất. Kiểm tra cấu hình tích hợp.");
        }
        catch (System.Text.Json.JsonException)
        {
            throw new FactoryException(502, "FSCM trả dữ liệu lịch sản xuất không hợp lệ.");
        }
    }
    public Task<FscmWarehouse> WarehouseAsync(Guid id, string token, CancellationToken ct) =>
        Send<FscmWarehouse>(HttpMethod.Get, $"api/v1/warehouses/{id}", null, token, ct, "Không tìm thấy kho đích trong FSCM.");
    public async Task<FscmProduct[]> ProductsAsync(string token, CancellationToken ct)
    {
        var all = new List<FscmProduct>(); var page = 1;
        while (true)
        {
            var result = await Send<ProductPage>(HttpMethod.Get, $"api/v1/products?status=Published&page={page}&pageSize=100", null, token, ct);
            all.AddRange(result.Items);
            if (result.Items.Length == 0 || all.Count >= result.TotalCount) break;
            page++;
            if (page > 1000) throw new FactoryException(502, "Danh mục FSCM vượt giới hạn phân trang.");
        }
        return all.ToArray();
    }
    public Task<FscmWarehouse[]> WarehousesAsync(string token, CancellationToken ct) => Send<FscmWarehouse[]>(HttpMethod.Get, "api/v1/warehouses", null, token, ct);
    public Task<WarehouseShortage[]> ReceiptShortagesAsync(Guid receiptId, string token, CancellationToken ct) =>
        Send<WarehouseShortage[]>(HttpMethod.Get, $"api/v1/warehouse-documents/{receiptId}/receipt-reports", null, token, ct);

    private string ReplenishmentKey()
    {
        var key = configuration["Integration:ApiKey"];
        return string.IsNullOrWhiteSpace(key) || key.Length < 32
            ? throw new FactoryException(503, "Chưa cấu hình khóa kết nối yêu cầu sản xuất bù với FSCM.") : key;
    }
    public Task<FactoryReplenishment[]> ReplenishmentsAsync(CancellationToken ct) =>
        Send<FactoryReplenishment[]>(HttpMethod.Get, "api/v1/factory-traceability/replenishments", null, null, ct, integrationKey: ReplenishmentKey());
    public Task<FactoryReplenishment> StartReplenishmentAsync(Guid id, CancellationToken ct) =>
        Send<FactoryReplenishment>(HttpMethod.Post, $"api/v1/factory-traceability/replenishments/{id}/start", null, null, ct, integrationKey: ReplenishmentKey());
    public Task<FactoryReplenishment> CompleteReplenishmentAsync(Guid id, string factoryBatchCode, CancellationToken ct) =>
        Send<FactoryReplenishment>(HttpMethod.Post, $"api/v1/factory-traceability/replenishments/{id}/complete",
            new CompleteReplenishment(factoryBatchCode), null, ct, integrationKey: ReplenishmentKey());

    public async Task<Guid[]> HeldProductionIdsAsync(Guid[] batchIds, CancellationToken ct)
    {
        var key = configuration["Integration:ApiKey"];
        if (string.IsNullOrWhiteSpace(key) || key.Length < 32)
            throw new FactoryException(503, "Chưa cấu hình kết nối kiểm tra thu hồi tại FSCM.");
        try
        {
            return await Send<Guid[]>(HttpMethod.Post, "api/v1/factory-traceability/production-holds", batchIds, null, ct,
                integrationKey: key);
        }
        catch (FactoryException error) when (error.IsFscmUnavailable)
        {
            throw new FactoryException(503, "Chưa kết nối được FSCM để kiểm tra lô thu hồi. Thử lại trước khi xuất.");
        }
    }
}
