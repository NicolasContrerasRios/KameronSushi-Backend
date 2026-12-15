using KameronSushi.Application.Admin;
namespace KameronSushi.Application.Abstractions;
public interface IBeverageOptionStore
{
    Task<IReadOnlyList<AdminBeverageOption>> GetBeverageOptionsAsync(long productId,CancellationToken ct);
    Task<AdminBeverageOption> SaveBeverageOptionAsync(long productId,long? optionId,SaveBeverageOption value,CancellationToken ct);
    Task<AdminBeverageOption?> SetBeverageOptionAvailabilityAsync(long productId,long optionId,bool available,CancellationToken ct);
}
