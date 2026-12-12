using KameronSushi.Application.Ordering;
namespace KameronSushi.Application.Abstractions;
public interface IOrderingStore
{
    Task<OrderingConfiguration> GetAsync(CancellationToken token);
    Task<OrderingConfiguration> SaveAsync(OrderingSchedule schedule, CancellationToken token);
    Task<OrderingConfiguration> ControlAsync(OrderingControl control, CancellationToken token);
}
