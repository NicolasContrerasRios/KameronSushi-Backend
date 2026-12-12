using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
        const string dataId = "ORD01JTEST";
        const string requestId = "request-123";
        const string timestamp = "1781009491";
        var manifest = $"id:{dataId.ToLowerInvariant()};request-id:{requestId};ts:{timestamp};";
        var hash = Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(manifest))).ToLowerInvariant();
        var client = CreateClient(new MercadoPagoOptions
        {
            AccessToken = "TEST-token",
            WebhookSecret = secret,
            WebhookUrl = "https://example.test/api/webhooks/mercadopago",
            PublicBaseUrl = "https://backend.example.test"
        });

        Assert.True(client.ValidateWebhookSignature($"ts={timestamp},v1={hash}", requestId, dataId));
        Assert.False(client.ValidateWebhookSignature($"ts={timestamp},v1={new string('0', 64)}", requestId, dataId));
        Assert.False(client.ValidateWebhookSignature("firma-invalida", requestId, dataId));
    }

    [Fact]
    public void ValidateWebhookSignature_AcceptsOrdersManifestThatPreservesDataIdCase()
    {
        const string secret = "webhook-secret-test";
        const string dataId = "ORDTST01M9JX89FEE3SHQBGVVWSVNAPF";
        const string requestId = "request-orders-123";
        const string timestamp = "1797008424";
        var manifest = $"id:{dataId};request-id:{requestId};ts:{timestamp};";
        var hash = Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(manifest))).ToLowerInvariant();
        var client = CreateClient(new MercadoPagoOptions
        {
            AccessToken = "TEST-token",
            WebhookSecret = secret,
            WebhookUrl = "https://example.test/api/webhooks/mercadopago",
            PublicBaseUrl = "https://backend.example.test"
        });

        Assert.True(client.ValidateWebhookSignature($"ts={timestamp},v1={hash}", requestId, dataId));
    }

    [Fact]
    public void ValidateWebhookSignature_OmitsDataIdWhenOrdersSendsItOnlyInTheBody()
    {
        const string secret = "webhook-secret-test";
        const string requestId = "request-orders-with-body-id";
        const string timestamp = "1797008424";
        var manifest = $"request-id:{requestId};ts:{timestamp};";
        var hash = Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(manifest))).ToLowerInvariant();
        var client = CreateClient(new MercadoPagoOptions
        {
            AccessToken = "TEST-token",
            WebhookSecret = secret,
            WebhookUrl = "https://example.test/api/webhooks/mercadopago",
            PublicBaseUrl = "https://backend.example.test"
        });

        Assert.True(client.ValidateWebhookSignature($"ts={timestamp},v1={hash}", requestId, string.Empty));
    }

    [Fact]
    public void ValidateWebhookSignature_AcceptsHexDecodedSigningKeyUsedByOrders()
    {
        const string secret = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const string dataId = "ORDTST01M9TEST";
        const string requestId = "request-orders-hex-key";
        const string timestamp = "1797008424";
        var manifest = $"id:{dataId.ToLowerInvariant()};request-id:{requestId};ts:{timestamp};";
        var hash = Convert.ToHexString(HMACSHA256.HashData(
            Convert.FromHexString(secret),
            Encoding.UTF8.GetBytes(manifest))).ToLowerInvariant();
        var client = CreateClient(new MercadoPagoOptions
        {
            AccessToken = "TEST-token",
            WebhookSecret = secret,
            WebhookUrl = "https://example.test/api/webhooks/mercadopago",
            PublicBaseUrl = "https://backend.example.test"
        });

        Assert.True(client.ValidateWebhookSignature($"ts={timestamp},v1={hash}", requestId, dataId));
    }

    [Fact]
    public async Task CreateOrder_UsesOrdersApiAndKeepsTokenInAuthorizationHeader()
    {
        var handler = new RecordingHandler("""
            {"id":"ORD01JTEST","checkout_url":"https://www.mercadopago.cl/checkout/v1/redirect?pref_id=test"}
            """);
        var client = CreateClient(CreateOptions(), handler);
        var operationId = Guid.Parse("4cdebe08-1d82-4e6f-a9da-e7fc37aa0dcb");

        var order = await client.CreateOrderAsync(
            new MercadoPagoOrderRequest(
                operationId,
                18,
                15990,
                "Pedido #18",
                PayerEmail: "COMPRADOR@EXAMPLE.COM ",
                PayerFirstName: "Nicolas",
                PayerLastName: "Contreras"),
            CancellationToken.None);

        Assert.Equal("ORD01JTEST", order.OrderId);
        Assert.Contains("/checkout/v1/redirect", order.CheckoutUrl);
        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("/v1/orders", handler.Request.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer", handler.Request.Headers.Authorization!.Scheme);
        Assert.Equal("TEST-private-token", handler.Request.Headers.Authorization.Parameter);
        Assert.Equal(operationId.ToString("D"), handler.Request.Headers.GetValues("X-Idempotency-Key").Single());
        Assert.DoesNotContain("TEST-private-token", handler.Body!);
        Assert.Contains($"\"external_reference\":\"{operationId:N}\"", handler.Body!);
        Assert.Contains("\"type\":\"online\"", handler.Body!);
        Assert.Contains("\"processing_mode\":\"manual\"", handler.Body!);
        Assert.Contains("\"total_amount\":\"15990\"", handler.Body!);
        using var payload = JsonDocument.Parse(handler.Body!);
        Assert.Equal("APP ANDROID · Pedido #18", payload.RootElement.GetProperty("description").GetString());
        Assert.Equal("APP ANDROID · Pedido #18",
            payload.RootElement.GetProperty("items")[0].GetProperty("title").GetString());
        Assert.Contains("\"statement_descriptor\":\"KAMERON SUSHI\"", handler.Body!);
        Assert.Contains("\"email\":\"comprador@example.com\"", handler.Body!);
        Assert.Contains("\"first_name\":\"Nicolas\"", handler.Body!);
        Assert.Contains("\"last_name\":\"Contreras\"", handler.Body!);
        Assert.Contains("https://backend.example.test/api/payments/mercadopago/return/success", handler.Body!);
        Assert.DoesNotContain("kameronsushi://", handler.Body!);
        Assert.DoesNotContain("notification_url", handler.Body!);
    }

    [Fact]
    public async Task CreateDemoOrder_MarksReferenceAndReturnUrlsAsDemo()
    {
        var handler = new RecordingHandler("""
            {"id":"ORD-DEMO","checkout_url":"https://www.mercadopago.cl/checkout/v1/redirect?pref_id=demo"}
            """);
        var client = CreateClient(CreateOptions(), handler);
        var operationId = Guid.Parse("9f273dbe-9cf1-4e9e-9f25-f260f965bdf5");

        await client.CreateOrderAsync(
            new MercadoPagoOrderRequest(operationId, 0, 6990, "Demostración", IsDemo: true),
            CancellationToken.None);

        Assert.Contains($"demo_{operationId:N}", handler.Body!);
        Assert.Contains("demo=true", handler.Body!);
        using var payload = JsonDocument.Parse(handler.Body!);
        Assert.Equal("Demostración", payload.RootElement.GetProperty("description").GetString());
        Assert.DoesNotContain("APP ANDROID", payload.RootElement.GetProperty("description").GetString());
    }

    [Fact]
    public async Task GetOrder_NormalizesProcessedOrderAsApprovedPayment()
    {
        var handler = new RecordingHandler("""
            {
              "id":"ORD01JTEST",
              "external_reference":"4cdebe08-1d82-4e6f-a9da-e7fc37aa0dcb",
              "total_amount":"15990.00",
              "currency":"CLP",
              "status":"processed",
              "status_detail":"accredited",
              "last_updated_date":"2026-12-08T19:30:00.000-03:00",
              "transactions":{"payments":[{"id":"PAY01JTEST","status":"processed","status_detail":"accredited"}]}
            }
            """, HttpStatusCode.OK);
        var client = CreateClient(CreateOptions(), handler);

        var payment = await client.GetOrderAsync("ORD01JTEST", CancellationToken.None);

        Assert.Equal(HttpMethod.Get, handler.Request!.Method);
        Assert.Equal("/v1/orders/ORD01JTEST", handler.Request.RequestUri!.AbsolutePath);
        Assert.Equal("ORD01JTEST", payment.PaymentId);
        Assert.Equal(15990m, payment.Amount);
        Assert.Equal("CLP", payment.Currency);
        Assert.Equal("approved", payment.Status);
        Assert.Equal("accredited", payment.StatusDetail);
        Assert.NotNull(payment.ApprovedAt);
    }

    [Fact]
    public async Task GetOrder_NormalizesFailedOrderAsRejectedAndKeepsOriginalAmount()
    {
        var handler = new RecordingHandler("""
            {
              "id":"ORD-FAILED",
              "external_reference":"4cdebe08-1d82-4e6f-a9da-e7fc37aa0dcb",
              "total_amount":"15990.00",
              "total_paid_amount":"0.00",
              "currency":"CLP",
              "status":"failed",
              "status_detail":"cc_rejected_other_reason",
              "transactions":{"payments":[]}
            }
            """, HttpStatusCode.OK);
        var client = CreateClient(CreateOptions(), handler);

        var payment = await client.GetOrderAsync("ORD-FAILED", CancellationToken.None);

        Assert.Equal("ORD-FAILED", payment.PaymentId);
        Assert.Equal(15990m, payment.Amount);
        Assert.Equal("rejected", payment.Status);
        Assert.Null(payment.ApprovedAt);
    }

    [Fact]
    public async Task CreateOrder_IncludesStructuredApiErrorDetails()
    {
        var handler = new RecordingHandler("""
            {"error":"bad_request","message":"Invalid request","cause":[{"code":"property_value","description":"Invalid value for property","data":"config.online.success_url"}]}
            """, HttpStatusCode.BadRequest);
        var client = CreateClient(CreateOptions(), handler);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => client.CreateOrderAsync(
            new MercadoPagoOrderRequest(Guid.NewGuid(), 1, 6990, "Pedido de prueba"),
            CancellationToken.None));

        Assert.Contains("Invalid request", exception.Message);
        Assert.Contains("property_value", exception.Message);
        Assert.Contains("Invalid value for property", exception.Message);
        Assert.Contains("config.online.success_url", exception.Message);
    }

    [Fact]
    public async Task RefundOrder_TotalUsesRefundEndpointWithoutBodyAndWithIdempotency()
    {
        var handler = new RecordingHandler("""
            {
              "id":"ORD01JTEST","status":"refunded",
              "transactions":{"refunds":[{
                "id":"REF01JTEST","transaction_id":"PAY01JTEST",
                "amount":"15990","status":"processed"
              }]}
            }
            """);
        var client = CreateClient(CreateOptions(), handler);
        var requestId = Guid.Parse("cdce671b-6fee-46fb-8fdd-1796a0487d15");

        var refund = await client.RefundOrderAsync("ORD01JTEST", null, requestId, CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("/v1/orders/ORD01JTEST/refund", handler.Request.RequestUri!.AbsolutePath);
        Assert.Equal(requestId.ToString("D"), handler.Request.Headers.GetValues("X-Idempotency-Key").Single());
        Assert.Null(handler.Body);
        Assert.Equal("REF01JTEST", refund.RefundId);
        Assert.Equal("PAY01JTEST", refund.TransactionId);
        Assert.Equal(15990m, refund.Amount);
    }

    [Fact]
    public async Task RefundOrder_PartialGetsPaymentTransactionAndSendsIntegerAmount()
    {
        var handler = new SequenceHandler(
            (HttpStatusCode.OK, """
                {"id":"ORD01JTEST","transactions":{"payments":[{"id":"PAY01JTEST"}]}}
                """),
            (HttpStatusCode.Created, """
                {
                  "id":"ORD01JTEST","status":"processed","status_detail":"partially_refunded",
                  "transactions":{"refunds":[{
                    "id":"REF-PARTIAL","transaction_id":"PAY01JTEST",
                    "amount":"5000","status":"processed"
                  }]}
                }
                """));
        var client = CreateClient(CreateOptions(), handler);
        var requestId = Guid.NewGuid();

        var refund = await client.RefundOrderAsync("ORD01JTEST", 5000, requestId, CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(HttpMethod.Get, handler.Requests[0].Method);
        Assert.Equal(HttpMethod.Post, handler.Requests[1].Method);
        Assert.Contains("\"transactions\":[{\"id\":\"PAY01JTEST\",\"amount\":\"5000\"}]", handler.Bodies[1]);
        Assert.Equal(5000m, refund.Amount);
    }

    private static MercadoPagoOptions CreateOptions() => new()
    {
        AccessToken = "TEST-private-token",
        WebhookSecret = "secret",
        WebhookUrl = "https://example.test/api/webhooks/mercadopago",
        PublicBaseUrl = "https://backend.example.test",
        UseSandbox = true
    };

    private static MercadoPagoClient CreateClient(MercadoPagoOptions options, HttpMessageHandler? handler = null)
    {
        var httpClient = handler is null ? new HttpClient() : new HttpClient(handler);
        httpClient.BaseAddress = new Uri("https://api.mercadopago.com/");
        return new MercadoPagoClient(httpClient, Options.Create(options));
    }

    private sealed class RecordingHandler(string response, HttpStatusCode statusCode = HttpStatusCode.Created) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class SequenceHandler(params (HttpStatusCode Status, string Body)[] responses) : HttpMessageHandler
    {
        private int index;
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            var response = responses[index++];
            return new HttpResponseMessage(response.Status)
            {
                Content = new StringContent(response.Body, Encoding.UTF8, "application/json")
            };
        }
    }
}
