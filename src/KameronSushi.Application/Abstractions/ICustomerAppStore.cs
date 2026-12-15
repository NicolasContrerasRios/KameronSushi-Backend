using KameronSushi.Application.Customers;

namespace KameronSushi.Application.Abstractions;

public interface ICustomerAppStore
{
    Task<CustomerSession> RegisterAsync(RegisterCustomer request, CancellationToken cancellationToken);
    Task<CustomerSession?> LoginAsync(LoginCustomer request, CancellationToken cancellationToken);
    Task<CustomerSession> LoginWithGoogleAsync(VerifiedGoogleIdentity identity, string phone, string? deviceName, CancellationToken cancellationToken);
    Task<CustomerProfile?> GetSessionCustomerAsync(string token, CancellationToken cancellationToken);
    Task RevokeSessionAsync(string token, CancellationToken cancellationToken);
    Task<bool> DeleteAccountAsync(long customerId, CancellationToken cancellationToken);
    Task<CustomerHome> GetHomeAsync(long? customerId, CancellationToken cancellationToken);
    Task<IReadOnlyList<CustomerOrderSummary>> GetOrdersAsync(long customerId, int limit, CancellationToken cancellationToken,
        int offset = 0, bool todayOnly = false, bool activeOnly = false, bool historyOnly = false);
    Task<CustomerOrderReceipt?> GetOrderReceiptAsync(long customerId, long orderId, CancellationToken cancellationToken);
    Task RegisterNotificationDeviceAsync(long customerId, RegisterNotificationDevice request, CancellationToken cancellationToken);
    Task DeactivateNotificationDeviceAsync(long customerId, string deviceToken, CancellationToken cancellationToken);
}
