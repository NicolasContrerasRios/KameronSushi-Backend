using System.Reflection;
using KameronSushi.Api.Controllers;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Customers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace KameronSushi.Tests;

public sealed class MercadoPagoCancellationTests
{
    [Fact]
    public async Task AuthenticatedCustomerCanCancelOnlyTheirPendingCheckout()
    {
        var posStore = DispatchProxy.Create<IPosStore, MercadoPagoCancellationStoreProxy>();
        var customers = DispatchProxy.Create<ICustomerAppStore, MercadoPagoCancellationCustomerProxy>();
        var controller = new MercadoPagoController(posStore, customers, null!)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.Request.Headers.Authorization = "Bearer customer-session";
        var operationId = Guid.NewGuid();

        Assert.IsType<NoContentResult>(await controller.CancelCheckout(operationId, CancellationToken.None));
        var proxy = (MercadoPagoCancellationStoreProxy)(object)posStore;
        Assert.Equal(operationId, proxy.OperationId);
        Assert.Equal(27, proxy.CustomerId);
    }

    [Fact]
    public async Task CancellationRequiresCustomerSession()
    {
        var posStore = DispatchProxy.Create<IPosStore, MercadoPagoCancellationStoreProxy>();
        var customers = DispatchProxy.Create<ICustomerAppStore, MercadoPagoCancellationCustomerProxy>();
        var controller = new MercadoPagoController(posStore, customers, null!)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        Assert.IsType<UnauthorizedResult>(await controller.CancelCheckout(Guid.NewGuid(), CancellationToken.None));
        Assert.Null(((MercadoPagoCancellationStoreProxy)(object)posStore).OperationId);
    }
}

public class MercadoPagoCancellationStoreProxy : DispatchProxy
{
    public Guid? OperationId { get; private set; }
    public long CustomerId { get; private set; }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name != nameof(IPosStore.CancelMercadoPagoCheckoutAsync)) throw new NotSupportedException();
        OperationId = (Guid)args![0]!;
        CustomerId = (long)args[1]!;
        return Task.FromResult(true);
    }
}

public class MercadoPagoCancellationCustomerProxy : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name == nameof(ICustomerAppStore.GetSessionCustomerAsync))
            return Task.FromResult<CustomerProfile?>(new(27, "Cliente", "56912345678", null, 0));
        throw new NotSupportedException();
    }
}
