namespace KameronSushi.Application.Abstractions;

public interface IPushNotificationService
{
    Task NotifyPreparationRequestAsync(KameronSushi.Application.Pos.PreparationRequest request,CancellationToken cancellationToken) => Task.CompletedTask;
    Task NotifyLocalOpenedAsync(CancellationToken cancellationToken);
    Task NotifyOrderReadyAsync(long orderId, CancellationToken cancellationToken);
    Task NotifyOrderOutForDeliveryAsync(long orderId, CancellationToken cancellationToken);
}
