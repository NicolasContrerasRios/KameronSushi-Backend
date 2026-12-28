using KameronSushi.Application.Pos;
using KameronSushi.Application.Payments;

namespace KameronSushi.Application.Abstractions;

public interface IPosStore
{
    Task<CheckoutReservation> ReserveCheckoutAsync(Guid clientOrderId, long userId, CancellationToken cancellationToken);
    Task<IReadOnlyList<CatalogProduct>> GetCatalogAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ComplementRecommendation>> GetComplementRecommendationsAsync(
        IReadOnlyList<long> productIds, IReadOnlyList<long> candidateIds, CancellationToken cancellationToken);
    Task<CreatedOrder> CreateCustomerOrderAsync(CreateCustomerOrder command, long? authenticatedCustomerId, CancellationToken cancellationToken);
    Task<MercadoPagoCheckout?> GetMercadoPagoCheckoutAsync(Guid operationId, long customerId, CancellationToken cancellationToken);
    Task<MercadoPagoCheckout> SaveMercadoPagoCheckoutAsync(SaveMercadoPagoCheckout checkout, long customerId, CancellationToken cancellationToken);
    Task<bool> CancelMercadoPagoCheckoutAsync(Guid operationId, long customerId, CancellationToken cancellationToken);
    Task ProcessMercadoPagoPaymentAsync(ProcessMercadoPagoPayment payment, CancellationToken cancellationToken);
    Task<CustomerLoyalty?> GetCustomerLoyaltyByPhoneAsync(string phone, CancellationToken cancellationToken);
    Task<CreatedOrder> CreateLocalOrderAsync(CreateLocalOrder command, long userId, CancellationToken cancellationToken);
    Task<CreatedOrder> CollectLocalOrderAsync(long orderId, CollectLocalOrder request, long userId, CancellationToken cancellationToken) => throw new NotSupportedException();
    Task<IReadOnlyList<PosOrderSummary>> GetOrdersAsync(
        string? status, int limit, long? shiftId, CancellationToken cancellationToken);
    Task<PosOrderDetails?> GetOrderAsync(long orderId, CancellationToken cancellationToken);
    Task<IReadOnlyList<OrderStateChange>> GetOrderHistoryAsync(long orderId, CancellationToken cancellationToken);
    Task<bool> CancelOrderAsync(long orderId, string reason, long userId, CancellationToken cancellationToken);
    Task<MercadoPagoRefundPreparation?> PrepareMercadoPagoRefundAsync(
        long orderId, RefundOrder request, long userId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("El almacenamiento no admite reembolsos.");
    Task<PaymentRefund> CompleteMercadoPagoRefundAsync(
        Guid requestId, MercadoPagoRefund refund, CancellationToken cancellationToken) =>
        throw new NotSupportedException("El almacenamiento no admite reembolsos.");
    Task MarkMercadoPagoRefundFailedAsync(
        Guid requestId, string error, CancellationToken cancellationToken) => Task.CompletedTask;
    Task<IReadOnlyList<KitchenOrderSummary>> GetKitchenOrdersAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<KitchenPerformanceSummary>> GetKitchenPerformanceAsync(CancellationToken cancellationToken);
    Task<bool> MarkOrderReadyAsync(long orderId, long userId, CancellationToken cancellationToken, string source = "cocina");
    Task<bool> MarkOrderOutForDeliveryAsync(long orderId, long userId, CancellationToken cancellationToken);
    Task<KitchenPrintJob?> ClaimKitchenPrintJobAsync(string workerId, CancellationToken cancellationToken, bool onlyDeferred = false);
    Task<bool> CompleteKitchenPrintJobAsync(Guid claimToken, string workerId, CancellationToken cancellationToken);
    Task<bool> FailKitchenPrintJobAsync(Guid claimToken, string workerId, string error, CancellationToken cancellationToken);
    Task<CashShift?> GetCurrentShiftAsync(CancellationToken cancellationToken);
    Task<CashShift?> UpdateEstimatedWaitAsync(long shiftId, UpdateEstimatedWait request, CancellationToken cancellationToken);
    Task<CashShift> OpenShiftAsync(decimal openingAmount, bool isTest, long userId, CancellationToken cancellationToken);
    Task<CashShiftReport?> GetShiftReportAsync(long shiftId, CancellationToken cancellationToken);
    Task<CashMovement?> AddCashMovementAsync(long shiftId, CreateCashMovement movement, CancellationToken cancellationToken);
    Task<CashShiftReport?> CloseShiftAsync(long shiftId, CloseCashShift request, long userId, CancellationToken cancellationToken);
}
