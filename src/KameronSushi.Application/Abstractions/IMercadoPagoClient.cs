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
    Task<MercadoPagoRefund> RefundOrderAsync(
        string orderId,
        decimal? amount,
        Guid idempotencyKey,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("El cliente no admite reembolsos.");
    bool ValidateWebhookSignature(string signature, string requestId, string dataId);
}
