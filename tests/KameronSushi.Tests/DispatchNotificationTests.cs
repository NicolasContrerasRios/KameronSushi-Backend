using System.Reflection;
using System.Security.Claims;
using KameronSushi.Api.Controllers;
using KameronSushi.Application.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace KameronSushi.Tests;

public sealed class DispatchNotificationTests
{
    [Theory]
    [InlineData("success")]
    [InlineData("missing")]
    [InlineData("conflict")]
    public async Task DispatchKeepsOutForDeliveryEventOnlyAfterSuccessfulStateChange(string outcome)
    {
        var store = DispatchProxy.Create<IPosStore, DispatchStoreProxy>();
        var proxy = (DispatchStoreProxy)(object)store;
        proxy.Outcome = outcome;
        var notifications = new DispatchNotifications();
        var controller = new PosController(store, notifications) {
            ControllerContext = new ControllerContext {
                HttpContext = new DefaultHttpContext {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "7")], "test"))
                }
            }
        };
        var result = await controller.MarkOutForDelivery(12, CancellationToken.None);
        Assert.Equal(12, proxy.OrderId);
        Assert.Equal(7, proxy.UserId);
        if (outcome == "success") {
            Assert.IsType<NoContentResult>(result);
            Assert.Equal(12, notifications.OrderId);
            Assert.Equal(1, notifications.Calls);
        } else {
            Assert.Equal(0, notifications.Calls);
            if (outcome == "missing") Assert.IsType<NotFoundResult>(result);
            else Assert.Equal(409, Assert.IsType<ObjectResult>(result).StatusCode);
        }
    }
}

public class DispatchStoreProxy : DispatchProxy
{
    public string Outcome { get; set; } = "success";
    public long OrderId { get; private set; }
    public long UserId { get; private set; }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name != nameof(IPosStore.MarkOrderOutForDeliveryAsync)) throw new NotSupportedException();
        OrderId = (long)args![0]!;
        UserId = (long)args[1]!;
        return Outcome == "conflict"
            ? Task.FromException<bool>(new InvalidOperationException("El pedido ya fue cerrado."))
            : Task.FromResult(Outcome == "success");
    }
}

public sealed class DispatchNotifications : IPushNotificationService
{
    public int Calls { get; private set; }
    public long OrderId { get; private set; }
    public Task NotifyLocalOpenedAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task NotifyOrderReadyAsync(long id, CancellationToken ct) => throw new NotSupportedException();
    public Task NotifyOrderOutForDeliveryAsync(long id, CancellationToken ct) {
        OrderId = id; Calls++; return Task.CompletedTask;
    }
}
