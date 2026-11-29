using System.Reflection;
using System.Security.Claims;
using KameronSushi.Api.Controllers;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Pos;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace KameronSushi.Tests;

public sealed class CheckoutReservationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReservationUsesAuthenticatedCashierAndNeverStartsKitchenOrNotifications(bool invalid)
    {
        var store = DispatchProxy.Create<IPosStore, ReservationStoreProxy>();
        var proxy = (ReservationStoreProxy)(object)store;
        proxy.Invalid = invalid;
        var notifications = new DispatchNotifications();
        var controller = new PosController(store, notifications) {
            ControllerContext = new ControllerContext {
                HttpContext = new DefaultHttpContext {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "7")], "test"))
                }
            }
        };
        var id = Guid.NewGuid();
        var response = await controller.ReserveCheckout(new ReserveCheckout(id), CancellationToken.None);
        Assert.Equal(id, proxy.OperationId);
        Assert.Equal(7, proxy.UserId);
        Assert.Equal(0, notifications.Calls);
        if (invalid)
            Assert.Equal(400, Assert.IsType<ObjectResult>(response.Result).StatusCode);
        else
            Assert.Equal(new CheckoutReservation(id, 10, 6), Assert.IsType<OkObjectResult>(response.Result).Value);
    }
}

public class ReservationStoreProxy : DispatchProxy
{
    public bool Invalid { get; set; }
    public Guid OperationId { get; private set; }
    public long UserId { get; private set; }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name != nameof(IPosStore.ReserveCheckoutAsync))
            throw new NotSupportedException("Reservar no debe ejecutar otras operaciones del store.");
        OperationId = (Guid)args![0]!;
        UserId = (long)args[1]!;
        return Invalid
            ? Task.FromException<CheckoutReservation>(new ArgumentException("No hay turno abierto."))
            : Task.FromResult(new CheckoutReservation(OperationId, 10, 6));
    }
}
