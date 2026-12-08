using System.Net;
using System.Security.Cryptography;
using System.Text;
using KameronSushi.Application.Payments;
using KameronSushi.Infrastructure.Configuration;
using KameronSushi.Infrastructure.Payments;
using Microsoft.Extensions.Options;
using Xunit;

namespace KameronSushi.Tests;

public sealed class MercadoPagoClientTests
{
    [Fact]
    public void ValidateWebhookSignature_AcceptsTheExpectedHmac()
    {
        const string secret = "webhook-secret-test";
        const string dataId = "987654321";
        const string requestId = "request-123";
        const string timestamp = "1781009491";
        var manifest = $"id:{dataId};request-id:{requestId};ts:{timestamp};";
        var hash = Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(manifest))).ToLowerInvariant();
        var client = CreateClient(new MercadoPagoOptions
        {
            AccessToken = "TEST-token",
            WebhookSecret = secret,
            WebhookUrl = "https://example.test/api/webhooks/mercadopago"
        });

        Assert.True(client.ValidateWebhookSignature($"ts={timestamp},v1={hash}", requestId, dataId));
        Assert.False(client.ValidateWebhookSignature($"ts={timestamp},v1={new string('0', 64)}", requestId, dataId));
        Assert.False(client.ValidateWebhookSignature("firma-invalida", requestId, dataId));
    }

    [Fact]
    public async Task CreatePreference_UsesSandboxUrlAndKeepsTokenInAuthorizationHeader()
    {
        var handler = new RecordingHandler("""
            {"id":"pref-123","init_point":"https://www.mercadopago.cl/init","sandbox_init_point":"https://sandbox.mercadopago.cl/init"}
            """);
        var client = CreateClient(new MercadoPagoOptions
        {
            AccessToken = "TEST-private-token",
            WebhookSecret = "secret",
            WebhookUrl = "https://example.test/api/webhooks/mercadopago",
            UseSandbox = true
        }, handler);
        var operationId = Guid.Parse("4cdebe08-1d82-4e6f-a9da-e7fc37aa0dcb");

        var preference = await client.CreatePreferenceAsync(
            new MercadoPagoPreferenceRequest(operationId, 18, 15990, "Pedido #18"),
            CancellationToken.None);

        Assert.Equal("pref-123", preference.PreferenceId);
        Assert.Equal("https://sandbox.mercadopago.cl/init", preference.CheckoutUrl);
        Assert.Equal("Bearer", handler.Request!.Headers.Authorization!.Scheme);
        Assert.Equal("TEST-private-token", handler.Request.Headers.Authorization.Parameter);
        Assert.Equal(operationId.ToString("D"), handler.Request.Headers.GetValues("X-Idempotency-Key").Single());
        Assert.DoesNotContain("TEST-private-token", handler.Body!);
        Assert.Contains(operationId.ToString("D"), handler.Body!);
    }

    [Fact]
    public async Task CreateDemoPreference_MarksReferenceAndReturnUrlsAsDemo()
    {
        var handler = new RecordingHandler("""
            {"id":"pref-demo","sandbox_init_point":"https://sandbox.mercadopago.cl/demo"}
            """);
        var client = CreateClient(new MercadoPagoOptions
        {
            AccessToken = "TEST-private-token",
            WebhookSecret = "secret",
            WebhookUrl = "https://example.test/api/webhooks/mercadopago",
            UseSandbox = true
        }, handler);
        var operationId = Guid.Parse("9f273dbe-9cf1-4e9e-9f25-f260f965bdf5");

        await client.CreatePreferenceAsync(
            new MercadoPagoPreferenceRequest(operationId, 0, 6990, "Demostración", IsDemo: true),
            CancellationToken.None);

        Assert.Contains($"demo:{operationId:D}", handler.Body!);
        Assert.Contains("demo=1", handler.Body!);
    }

    private static MercadoPagoClient CreateClient(MercadoPagoOptions options, HttpMessageHandler? handler = null)
    {
        var httpClient = handler is null ? new HttpClient() : new HttpClient(handler);
        httpClient.BaseAddress = new Uri("https://api.mercadopago.com/");
        return new MercadoPagoClient(httpClient, Options.Create(options));
    }

    private sealed class RecordingHandler(string response) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            };
        }
    }
}
