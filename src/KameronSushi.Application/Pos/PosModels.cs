namespace KameronSushi.Application.Pos;

public sealed record ComplementRecommendation(long ProductId, string Reason);

public sealed record ReserveCheckout(Guid ClientOrderId);
public sealed record CheckoutReservation(Guid ClientOrderId, long ShiftId, int OrderNumber);

public sealed record CatalogProduct(
    long Id,
    string Name,
    string Category,
    string? Description,
    decimal Price,
    decimal? OriginalPrice,
    string? ImageUrl,
    bool Available,
    int PromotionRollCount,
    int PromotionSauceCount,
    int PromotionMaxSameOption,
    IReadOnlyList<CatalogRollOption> Options,
    IReadOnlyList<CatalogWrapper> Wrappers,
    IReadOnlyList<CatalogSauce> Sauces,
    IReadOnlyList<CatalogSelection> Selections,
    IReadOnlyList<CatalogBeverageOption>? BeverageOptions = null,
    bool RequiresBeverageOption = false,
    IReadOnlyList<string>? CondimentOptions = null);

public sealed record CatalogBeverageOption(long Id,string Name);

// Se conserva durante la transición para las cajas que aún usan el catálogo anterior.
public sealed record CatalogSelection(
    long OptionId,
    long ProductWrapperId,
    long SauceId,
    string Label,
    string Details,
    decimal PriceAdjustment);

public sealed record CatalogRollOption(
    long OptionId,
    long SourceProductId,
    short Number,
    string Name,
    string Ingredients,
    long? FixedWrapperId);

public sealed record CatalogWrapper(
    long ProductWrapperId,
    long SourceProductId,
    string Name,
    decimal PriceAdjustment,
    bool IsDefault,
    bool Available);

public sealed record CatalogSauce(long SauceId, string Name, string? Description, long? ExtraProductId = null, decimal ExtraPrice = 0);

public sealed record CreateLocalOrder(
    IReadOnlyList<CreateLocalOrderItem> Items,
    IReadOnlyList<CreateLocalPayment> Payments,
    long? CustomerId = null,
    IReadOnlyList<CreateRewardItem>? Rewards = null,
    Guid? ClientOrderId = null,
    bool IsOfflineSale = false,
    string? ContactPhone = null,
    string DeliveryType = "retiro",
    LocalDeliveryDetails? Delivery = null,
    string? ContactName = null,
    bool PayLater = false);

public sealed record LocalDeliveryDetails(string Address, string Phone, string? Zone = null, string? Name = null);

public sealed record CollectLocalOrder(Guid RequestId, IReadOnlyList<CreateLocalPayment> Payments);

public sealed record CancelOrder(string Reason);

public sealed record RefundOrder(Guid RequestId, decimal? Amount, string Reason);

public sealed record MercadoPagoRefundPreparation(
    Guid RequestId,
    long PaymentId,
    string ProviderOrderId,
    decimal Amount,
    bool IsTotal);

public sealed record PaymentRefund(
    Guid RequestId,
    long PaymentId,
    decimal Amount,
    string Reason,
    string Status,
    string? ProviderRefundId,
    DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt);

public sealed record OrderStateChange(
    long ChangeId,
    string? PreviousStatus,
    string Status,
    string? Reason,
    string Source,
    long? ChangedByUserId,
    string? ChangedByName,
    DateTimeOffset ChangedAt);

public sealed record CreateLocalOrderItem(
    long ProductId,
    long? OptionId,
    long? ProductWrapperId,
    long? SauceId,
    int Quantity = 1,
    decimal? UnitPrice = null,
    IReadOnlyList<CreatePromotionRollSelection>? PromotionRolls = null,
    IReadOnlyList<CreatePromotionSauceSelection>? PromotionSauces = null,
    IReadOnlyList<string>? Condiments = null,
    long? BeverageOptionId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Note = null);

public sealed record CreatePromotionRollSelection(long OptionId, long ProductWrapperId);
public sealed record CreatePromotionSauceSelection(long SauceId, int Quantity);

public sealed record CreateLocalPayment(string Method, decimal Amount);

public sealed record CreateCustomerOrder(
    Guid ClientOrderId,
    string DeliveryType,
    string PaymentMethod,
    CustomerOrderContact Customer,
    CustomerDeliveryAddress? Delivery,
    IReadOnlyList<CreateLocalOrderItem> Items,
    IReadOnlyList<CreateRewardItem>? Rewards = null,
    Guid? PreparationRequestId = null);

public sealed record CustomerOrderContact(string Name, string Phone);

public sealed record CustomerDeliveryAddress(
    string Street,
    string Number,
    string County,
    string? Reference = null,
    string? Zone = null);

public sealed record CustomerOrderingAvailability(
    bool IsOpen,
    int? EstimatedWaitMinMinutes = null,
    int? EstimatedWaitMaxMinutes = null);

public sealed record CreateRewardItem(long RewardProductId, int Quantity = 1);

public sealed record CreatedOrder(
    long OrderId, decimal Total, decimal Paid, decimal Change,
    DateTimeOffset CreatedAt, int? RemainingPoints = null, int? OrderNumber = null, bool PaymentPending = false);

public sealed record CustomerLoyalty(
    long CustomerId, string Name, string Phone, int Points,
    IReadOnlyList<RewardCatalogItem> Rewards);

public sealed record RewardCatalogItem(
    long RewardProductId, long ProductId, string Name, string? Description,
    int PointsCost, int? Stock, int? LimitPerOrder);

public sealed record PosOrderSummary(
    long OrderId,
    string Status,
    string DeliveryType,
    string Channel,
    decimal Total,
    int ItemCount,
    string? CustomerName,
    DateTimeOffset CreatedAt,
    int? OrderNumber = null, bool PaymentPending = false);

public sealed record PosOrderDetails(
    long OrderId,
    string Status,
    string DeliveryType,
    string Channel,
    decimal Subtotal,
    decimal Discount,
    decimal ShippingCost,
    decimal Total,
    string? Notes,
    string? CustomerName,
    string? CustomerPhone,
    string? ContactPhone,
    string? DeliveryAddress,
    DateTimeOffset CreatedAt,
    IReadOnlyList<PosOrderItem> Items,
    IReadOnlyList<PosOrderPayment> Payments,
    int? OrderNumber = null, bool PaymentPending = false);

public sealed record PosOrderItem(
    long DetailId,
    long ProductId,
    string Name,
    int Quantity,
    decimal UnitPrice,
    decimal Subtotal,
    string? Details);

public sealed record PosOrderPayment(
    long PaymentId,
    string Method,
    string Status,
    decimal Amount,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PaidAt,
    string Provider,
    decimal RefundedAmount);

public sealed record KitchenOrderSummary(
    long OrderId,
    string Status,
    string DeliveryType,
    DateTimeOffset CreatedAt,
    IReadOnlyList<string> Products,
    int? OrderNumber = null);

public sealed record KitchenPerformanceSummary(
    string DeliveryType,
    int CompletedOrders,
    double? AverageReadyMinutes);

public sealed record ClaimKitchenPrintJob(string WorkerId, bool OnlyDeferred = false);
public sealed record CompleteKitchenPrintJob(string WorkerId);
public sealed record FailKitchenPrintJob(string WorkerId, string Error);

public sealed record KitchenPrintJob(
    Guid ClaimToken,
    long OrderId,
    string DeliveryType,
    string Channel,
    DateTimeOffset CreatedAt,
    string? CustomerName,
    string? CustomerPhone,
    string? DeliveryAddress,
    IReadOnlyList<KitchenPrintItem> Items,
    int? OrderNumber = null, bool PaymentPending = false);

public sealed record KitchenPrintItem(int Quantity, string Name, string? Details);

public sealed record CashShift(
    long ShiftId,
    string Status,
    DateTimeOffset OpenedAt,
    DateTimeOffset? ClosedAt,
    long OpenedByUserId,
    string OpenedByName,
    decimal OpeningAmount,
    bool IsTest,
    int? EstimatedWaitMinMinutes = null,
    int? EstimatedWaitMaxMinutes = null);

public sealed record OpenCashShift(decimal OpeningAmount, bool IsTest = false);
public sealed record UpdateEstimatedWait(int? MinMinutes, int? MaxMinutes);
public sealed record CloseCashShift(decimal CountedCash, string? Notes);
public sealed record CreateCashMovement(string Type, decimal Amount, string Reason);
public sealed record CashMovement(long MovementId, string Type, decimal Amount, string Reason, DateTimeOffset CreatedAt);
public sealed record ShiftOrderReport(
    long OrderId, string DeliveryType, decimal Total, DateTimeOffset CreatedAt,
    int? OrderNumber = null);
public sealed record CashShiftReport(
    CashShift Shift,
    int OrderCount,
    decimal TotalSales,
    decimal CashSales,
    decimal CardSales,
    decimal EdenredSales,
    decimal OtherSales,
    decimal CashIncome,
    decimal CashWithdrawals,
    decimal CashExpenses,
    decimal ExpectedCash,
    decimal? CountedCash,
    decimal? CashDifference,
    IReadOnlyList<ShiftOrderReport> Orders,
    IReadOnlyList<CashMovement> Movements);
