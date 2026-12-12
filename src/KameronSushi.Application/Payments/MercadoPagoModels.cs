namespace KameronSushi.Application.Payments;

public sealed record MercadoPagoOrderRequest(
    Guid OperationId,
    int OrderNumber,
    decimal Amount,
    string Description,
    bool IsDemo = false,
    string? PayerEmail = null,
    string? PayerFirstName = null,
    string? PayerLastName = null);

public sealed record DemoMercadoPagoCheckoutRequest(
    Guid OperationId,
    int Amount,
    string DeliveryType);

public sealed record MercadoPagoOrder(
    string OrderId,
    string CheckoutUrl);

public sealed record MercadoPagoPayment(
    string PaymentId,
    string ExternalReference,
    decimal Amount,
    string Currency,
    string Status,
    string? StatusDetail,
    DateTimeOffset? ApprovedAt);

public sealed record MercadoPagoRefund(
    string OrderId,
    string RefundId,
    string TransactionId,
    decimal Amount,
    string Status);

public sealed record MercadoPagoCheckout(
    Guid OperationId,
    long OrderId,
    int OrderNumber,
    decimal Amount,
    string DeliveryType,
    string PreferenceId,
    string CheckoutUrl,
    string Status,
    int? RemainingPoints = null);

public sealed record SaveMercadoPagoCheckout(
    Guid OperationId,
    long OrderId,
    string PreferenceId,
    string CheckoutUrl,
    decimal Amount);

public sealed record ProcessMercadoPagoPayment(
    string EventId,
    string EventType,
    MercadoPagoPayment Payment);
