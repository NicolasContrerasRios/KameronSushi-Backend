using KameronSushi.Application.Admin;

namespace KameronSushi.Application.Abstractions;

public interface IProductCondimentStore
{
    Task<AdminProductCondiments> GetProductCondimentsAsync(long productId, CancellationToken ct);
    Task<AdminProductCondiments> SaveProductCondimentsAsync(long productId, SaveProductCondiments value, CancellationToken ct);
}
