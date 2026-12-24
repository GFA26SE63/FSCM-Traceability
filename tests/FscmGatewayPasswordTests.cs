using System.Net;
using System.Net.Http.Json;
using Fscm.Traceability.Models;
using Fscm.Traceability.Services;
using Microsoft.Extensions.Configuration;

public sealed class FscmGatewayPasswordTests
{
    [Theory]
    [InlineData("Mật khẩu sai, vui lòng thử lại.", "Mật khẩu sai, vui lòng thử lại.")]
    [InlineData(null, "Mật khẩu sai, vui lòng thử lại.")]
    [InlineData("Vui lòng nhập mật khẩu hiện tại.", "Vui lòng nhập mật khẩu hiện tại.")]
    public async Task Verify_password_uses_the_Fscm_problem_title_or_fallback(string? upstreamTitle, string expected)
    {
        using var client = new HttpClient(new InvalidPasswordResponse(upstreamTitle)) { BaseAddress = new Uri("https://fscm.test/") };
        var gateway = new FscmGateway(client, new ConfigurationBuilder().Build());

        var error = await Assert.ThrowsAsync<FactoryException>(() =>
            gateway.VerifyPasswordAsync(new VerifyFactoryPasswordRequest("incorrect"), "test-token", default));

        Assert.Equal(400, error.Status);
        Assert.Equal(expected, error.Message);
    }

    private sealed class InvalidPasswordResponse(string? title) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = JsonContent.Create(new { title, status = 400 })
            });
    }
}
