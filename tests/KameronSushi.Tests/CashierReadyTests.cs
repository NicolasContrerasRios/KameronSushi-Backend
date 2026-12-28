using System.Reflection;
using System.Security.Claims;
using KameronSushi.Api.Controllers;
using KameronSushi.Application.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace KameronSushi.Tests;

public sealed class CashierReadyTests
{
    [Theory]
    [InlineData("success")]
    [InlineData("missing")]
    [InlineData("conflict")]
    public async Task MarksReadyAsCashierAndNotifiesOnlyAfterSuccessfulTransition(string outcome)
    {
        var store = DispatchProxy.Create<IPosStore, ReadyStoreProxy>();
        var proxy = (ReadyStoreProxy)(object)store;
        proxy.Outcome = outcome;
        var notifications = new ReadyNotifications();
        var controller = new PosController(store, notifications) {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "7")], "test"))
            } }
        };
        var result = await controller.MarkReady(12, CancellationToken.None);
        Assert.Equal(12, proxy.OrderId);
        Assert.Equal(7, proxy.UserId);
        Assert.Equal("caja", proxy.Source);
        if (outcome == "success") {
            Assert.IsType<NoContentResult>(result);
            Assert.Equal(new long[] { 12 }, notifications.Orders);
        } else {
            Assert.Empty(notifications.Orders);
            if (outcome == "missing") Assert.IsType<NotFoundResult>(result);
            else Assert.Equal(409, Assert.IsType<ObjectResult>(result).StatusCode);
        }
    }

    [Fact]
    public void CashierActionDoesNotBroadenKitchenAccess()
    {
        Assert.Equal("administrador,caja", typeof(PosController).GetCustomAttribute<AuthorizeAttribute>()!.Roles);
        Assert.Equal("administrador,cocina", typeof(KitchenController).GetCustomAttribute<AuthorizeAttribute>()!.Roles);
    }
}

public class ReadyStoreProxy : DispatchProxy
{
    public string Outcome = "success";
    public long OrderId, UserId;
    public string? Source;
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name != nameof(IPosStore.MarkOrderReadyAsync)) throw new NotSupportedException();
        OrderId = (long)args![0]!; UserId = (long)args[1]!; Source = (string)args[3]!;
        return Outcome == "conflict" ? Task.FromException<bool>(new InvalidOperationException("El pedido ya no está en preparación."))
            : Task.FromResult(Outcome == "success");
    }
}

public sealed class ReadyNotifications : IPushNotificationService
{
    public List<long> Orders = [];
    public Task NotifyLocalOpenedAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task NotifyOrderOutForDeliveryAsync(long id, CancellationToken ct) => throw new NotSupportedException();
    public Task NotifyOrderReadyAsync(long id, CancellationToken ct) { Orders.Add(id); return Task.CompletedTask; }
}
