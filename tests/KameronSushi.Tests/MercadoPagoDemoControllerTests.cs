using KameronSushi.Api.Controllers;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Payments;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace KameronSushi.Tests;

public sealed class MercadoPagoDemoControllerTests
{
    [Fact]
    public async Task CreateCheckout_CreatesOnlyASandboxDemoPreference()
    {
        var client = new DemoMercadoPagoClient(isSandbox: true);
        var controller = new MercadoPagoDemoController(client);
        var operationId = Guid.Parse("881a625f-ddd7-426a-84bd-ddfb1c85a8e5");

        var response = await controller.CreateCheckout(
            new DemoMercadoPagoCheckoutRequest(operationId, 6990, "retiro"),
            CancellationToken.None);

        var created = Assert.IsType<CreatedResult>(response.Result);
        var checkout = Assert.IsType<MercadoPagoCheckout>(created.Value);
        Assert.Equal(0, checkout.OrderId);
        Assert.Equal("pendiente", checkout.Status);
        Assert.True(client.LastRequest!.IsDemo);
        Assert.Equal(operationId, client.LastRequest.OperationId);
    }

    [Fact]
    public async Task CreateCheckout_IsNotAvailableOutsideSandbox()
    {
        var controller = new MercadoPagoDemoController(new DemoMercadoPagoClient(isSandbox: false));

        var response = await controller.CreateCheckout(
            new DemoMercadoPagoCheckoutRequest(Guid.NewGuid(), 6990, "retiro"),
            CancellationToken.None);

        Assert.IsType<NotFoundResult>(response.Result);
    }

    private sealed class DemoMercadoPagoClient(bool isSandbox) : IMercadoPagoClient
    {
        public bool IsConfigured => true;
        public bool IsSandbox => isSandbox;
        public MercadoPagoPreferenceRequest? LastRequest { get; private set; }

        public Task<MercadoPagoPreference> CreatePreferenceAsync(
            MercadoPagoPreferenceRequest request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(new MercadoPagoPreference("pref-demo", "https://sandbox.mercadopago.cl/demo"));
        }

        public Task<MercadoPagoPayment> GetPaymentAsync(string paymentId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public bool ValidateWebhookSignature(string signature, string requestId, string dataId) => false;
    }
}
