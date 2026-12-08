using KameronSushi.Application.Payments;

namespace KameronSushi.Application.Abstractions;

public interface IMercadoPagoClient
{
    bool IsConfigured { get; }
    bool IsSandbox { get; }
    Task<MercadoPagoOrder> CreateOrderAsync(
        MercadoPagoOrderRequest request,
        CancellationToken cancellationToken);
    Task<MercadoPagoPayment> GetOrderAsync(
        string orderId,
        CancellationToken cancellationToken);
    bool ValidateWebhookSignature(string signature, string requestId, string dataId);
}
