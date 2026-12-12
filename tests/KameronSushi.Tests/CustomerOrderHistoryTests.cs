using System.Reflection;
using KameronSushi.Api.Controllers;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Customers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace KameronSushi.Tests;

public sealed class CustomerOrderHistoryTests
{
    private static (CustomerOrderingController Controller, HistoryStoreProxy Store) Create(bool authenticated = true)
    {
        var store = DispatchProxy.Create<ICustomerAppStore, HistoryStoreProxy>();
        var controller = new CustomerOrderingController(null!, store, null!) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        if(authenticated) controller.Request.Headers.Authorization = "Bearer sample";
        return (controller, (HistoryStoreProxy)(object)store);
    }

    [Theory]
    [InlineData("today", true, false, false)]
    [InlineData("active", false, true, false)]
    [InlineData("history", false, false, true)]
    [InlineData("all", false, false, false)]
    public async Task HistoryAndTrackingRemainScopedToAuthenticatedCustomer(string scope, bool today, bool active, bool history)
    {
        var (controller, store) = Create();
        var result=await controller.GetOrders(11, CancellationToken.None, 20, scope);
        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(7L, store.Arguments![0]);
        Assert.Equal(11, store.Arguments[1]);
        Assert.Equal(20, store.Arguments[3]);
        Assert.Equal(today, store.Arguments[4]);
        Assert.Equal(active, store.Arguments[5]);
        Assert.Equal(history, store.Arguments[6]);
    }

    [Theory]
    [InlineData(-1, "today")]
    [InlineData(0, "unknown")]
    public async Task RejectsBadPaginationOrScope(int offset, string scope)
    {
        var (controller, store) = Create();
        Assert.IsType<BadRequestObjectResult>((await controller.GetOrders(10, CancellationToken.None, offset, scope)).Result);
        Assert.Null(store.Arguments);
    }

    [Fact]
    public async Task DoesNotReturnHistoryWithoutSession()
    {
        var (controller, store) = Create(false);
        Assert.IsType<UnauthorizedResult>((await controller.GetOrders()).Result);
        Assert.Null(store.Arguments);
    }
}

public class HistoryStoreProxy : DispatchProxy
{
    public object?[]? Arguments { get; private set; }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if(method?.Name == nameof(ICustomerAppStore.GetSessionCustomerAsync))
            return Task.FromResult<CustomerProfile?>(new(7, "Cliente", "56912345678", null, 0));
        if(method?.Name == nameof(ICustomerAppStore.GetOrdersAsync))
        {
            Arguments = args;
            return Task.FromResult<IReadOnlyList<CustomerOrderSummary>>([]);
        }
        throw new NotSupportedException();
    }
}
