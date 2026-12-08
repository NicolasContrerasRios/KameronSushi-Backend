using KameronSushi.Application.Payments;

namespace KameronSushi.Application.Abstractions;

public interface IMercadoPagoClient
{
    bool IsConfigured { get; }
    bool IsSandbox { get; }
    Task<MercadoPagoPreference> CreatePreferenceAsync(
        MercadoPagoPreferenceRequest request,
        CancellationToken cancellationToken);
    Task<MercadoPagoPayment> GetPaymentAsync(
        string paymentId,
        CancellationToken cancellationToken);
    bool ValidateWebhookSignature(string signature, string requestId, string dataId);
}
