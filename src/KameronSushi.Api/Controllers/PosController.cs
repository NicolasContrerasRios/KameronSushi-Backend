using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Pos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;

namespace KameronSushi.Api.Controllers;

[ApiController]
[Authorize(Roles = "administrador,caja")]
[Route("api/pos")]
public sealed class PosController(
    IPosStore store,
    IPushNotificationService notifications,
    IMercadoPagoClient? mercadoPago = null) : ControllerBase
{
    [HttpGet("shifts/current")]
    public async Task<ActionResult<CashShift>> GetCurrentShift(CancellationToken cancellationToken)
    {
        var shift = await store.GetCurrentShiftAsync(cancellationToken);
        return shift is null ? NoContent() : Ok(shift);
    }

    [HttpPost("shifts/open")]
    public async Task<ActionResult<CashShift>> OpenShift(OpenCashShift request, CancellationToken cancellationToken)
    {
        try
        {
            var wasAlreadyOpen = await store.GetCurrentShiftAsync(cancellationToken) is not null;
            var shift = await store.OpenShiftAsync(request.OpeningAmount, request.IsTest, GetUserId(), cancellationToken);
            if (!wasAlreadyOpen) await notifications.NotifyLocalOpenedAsync(cancellationToken);
            return Ok(shift);
        }
        catch (ArgumentException exception)
        {
            return CashOperationProblem(exception);
        }
    }

    [HttpPut("shifts/{shiftId:long}/estimated-wait")]
    public async Task<ActionResult<CashShift>> UpdateEstimatedWait(
        long shiftId, UpdateEstimatedWait request, CancellationToken cancellationToken)
    {
        try
        {
            var shift = await store.UpdateEstimatedWaitAsync(shiftId, request, cancellationToken);
            return shift is null ? NotFound() : Ok(shift);
        }
        catch (ArgumentException exception)
        {
            return CashOperationProblem(exception);
        }
    }

    [HttpGet("shifts/{shiftId:long}/report")]
    public async Task<ActionResult<CashShiftReport>> GetShiftReport(long shiftId, CancellationToken cancellationToken)
    {
        var report = await store.GetShiftReportAsync(shiftId, cancellationToken);
        return report is null ? NotFound() : Ok(report);
    }

    [HttpPost("shifts/{shiftId:long}/movements")]
    public async Task<ActionResult<CashMovement>> AddCashMovement(
        long shiftId, CreateCashMovement request, CancellationToken cancellationToken)
    {
        try
        {
            var movement = await store.AddCashMovementAsync(shiftId, request, cancellationToken);
            return movement is null ? NotFound() : Ok(movement);
        }
        catch (ArgumentException exception)
        {
            return CashOperationProblem(exception);
        }
    }

    [HttpPost("shifts/{shiftId:long}/close")]
    public async Task<ActionResult<CashShiftReport>> CloseShift(
        long shiftId, CloseCashShift request, CancellationToken cancellationToken)
    {
        try
        {
            var report = await store.CloseShiftAsync(shiftId, request, GetUserId(), cancellationToken);
            return report is null ? NotFound() : Ok(report);
        }
        catch (ArgumentException exception)
        {
            return CashOperationProblem(exception);
        }
    }

    private static readonly HashSet<string> ValidStatuses =
    [
        "borrador", "pendiente_pago", "confirmado", "en_preparacion",
        "listo", "en_reparto", "entregado", "cancelado"
    ];

    [HttpGet("catalog")]
    public async Task<ActionResult<IReadOnlyList<CatalogProduct>>> GetCatalog(CancellationToken cancellationToken) =>
        Ok(await store.GetCatalogAsync(cancellationToken));

    [HttpGet("customers/by-phone/{phone}/loyalty")]
    public async Task<ActionResult<CustomerLoyalty>> GetCustomerLoyalty(
        string phone, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(phone)) return BadRequest();
        var customer = await store.GetCustomerLoyaltyByPhoneAsync(phone, cancellationToken);
        return customer is null ? NotFound() : Ok(customer);
    }

    [HttpPost("orders/reserve")]
    public async Task<ActionResult<CheckoutReservation>> ReserveCheckout(
        ReserveCheckout request, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await store.ReserveCheckoutAsync(request.ClientOrderId, GetUserId(), cancellationToken));
        }
        catch (ArgumentException exception)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "No se pudo reservar el pedido", detail: exception.Message);
        }
    }

    [HttpPost("orders")]
    public async Task<ActionResult<CreatedOrder>> CreateOrder(
        [FromBody] CreateLocalOrder command,
        CancellationToken cancellationToken)
    {
        try
        {
            var created = await store.CreateLocalOrderAsync(command, GetUserId(), cancellationToken);
            return CreatedAtAction(nameof(GetOrder), new { orderId = created.OrderId }, created);
        }
        catch (ArgumentException exception)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Pedido inválido", detail: exception.Message);
        }
    }

    [HttpPost("orders/{orderId:long}/collect")]
    public async Task<ActionResult<CreatedOrder>> CollectOrder(long orderId, CollectLocalOrder request, CancellationToken ct)
    {
        try { return Ok(await store.CollectLocalOrderAsync(orderId, request, GetUserId(), ct)); }
        catch (ArgumentException ex) { return Problem(statusCode:409,title:"No se pudo cobrar el pedido",detail:ex.Message); }
    }

    [HttpGet("orders")]
    public async Task<ActionResult<IReadOnlyList<PosOrderSummary>>> GetOrders(
        [FromQuery] string? status,
        [FromQuery] int limit = 50,
        [FromQuery] long? shiftId = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedStatus = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToLowerInvariant();
        if (normalizedStatus is not null && !ValidStatuses.Contains(normalizedStatus))
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Estado inválido",
                detail: $"El estado '{status}' no existe.");
        }

        if (limit is < 1 or > 200)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Límite inválido",
                detail: "El límite debe estar entre 1 y 200.");
        }

        if (shiftId is <= 0)
        {
            return Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Turno inválido",
                detail: "El identificador del turno debe ser mayor que cero.");
        }

        return Ok(await store.GetOrdersAsync(normalizedStatus, limit, shiftId, cancellationToken));
    }

    [HttpGet("orders/{orderId:long}")]
    public async Task<ActionResult<PosOrderDetails>> GetOrder(long orderId, CancellationToken cancellationToken)
    {
        var order = await store.GetOrderAsync(orderId, cancellationToken);
        return order is null ? NotFound() : Ok(order);
    }

    [HttpGet("orders/{orderId:long}/history")]
    public async Task<ActionResult<IReadOnlyList<OrderStateChange>>> GetOrderHistory(
        long orderId, CancellationToken cancellationToken)
    {
        if (await store.GetOrderAsync(orderId, cancellationToken) is null) return NotFound();
        return Ok(await store.GetOrderHistoryAsync(orderId, cancellationToken));
    }

    [HttpPost("orders/{orderId:long}/cancel")]
    public async Task<IActionResult> CancelOrder(long orderId, CancelOrder request, CancellationToken cancellationToken)
    {
        try
        {
            return await store.CancelOrderAsync(orderId, request.Reason, GetUserId(), cancellationToken)
                ? NoContent() : NotFound();
        }
        catch (ArgumentException exception)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Cancelación inválida", detail: exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Transición no permitida", detail: exception.Message);
        }
    }

    [HttpPost("orders/{orderId:long}/refund")]
    public async Task<ActionResult<PaymentRefund>> RefundOrder(
        long orderId, RefundOrder request, CancellationToken cancellationToken)
    {
        if (mercadoPago is null)
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Mercado Pago no disponible", detail: "El cliente de pagos no está configurado.");
        MercadoPagoRefundPreparation? preparation;
        try
        {
            preparation = await store.PrepareMercadoPagoRefundAsync(
                orderId, request, GetUserId(), cancellationToken);
            if (preparation is null) return NotFound();
        }
        catch (ArgumentException exception)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "Reembolso inválido", detail: exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Reembolso no permitido", detail: exception.Message);
        }

        try
        {
            var providerRefund = await mercadoPago.RefundOrderAsync(
                preparation.ProviderOrderId,
                preparation.IsTotal ? null : preparation.Amount,
                preparation.RequestId,
                cancellationToken);
            return Ok(await store.CompleteMercadoPagoRefundAsync(
                preparation.RequestId, providerRefund, cancellationToken));
        }
        catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            await store.MarkMercadoPagoRefundFailedAsync(
                preparation.RequestId, exception.Message, CancellationToken.None);
            return Problem(statusCode: StatusCodes.Status502BadGateway,
                title: "Mercado Pago no confirmó el reembolso",
                detail: "La solicitud quedó registrada para revisión. No vuelvas a reembolsar el mismo pago hasta comprobar su estado en Mercado Pago.");
        }
    }

    [HttpPatch("orders/{orderId:long}/out-for-delivery")]
    public async Task<IActionResult> MarkOutForDelivery(long orderId, CancellationToken cancellationToken)
    {
        try
        {
            if (!await store.MarkOrderOutForDeliveryAsync(orderId, GetUserId(), cancellationToken)) return NotFound();
            await notifications.NotifyOrderOutForDeliveryAsync(orderId, cancellationToken);
            return NoContent();
        }
        catch (InvalidOperationException exception)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Transición no permitida", detail: exception.Message);
        }
    }

    [HttpPatch("orders/{orderId:long}/ready")]
    public async Task<IActionResult> MarkReady(long orderId, CancellationToken cancellationToken)
    {
        try
        {
            if (!await store.MarkOrderReadyAsync(orderId, GetUserId(), cancellationToken, "caja")) return NotFound();
            await notifications.NotifyOrderReadyAsync(orderId, cancellationToken);
            return NoContent();
        }
        catch (InvalidOperationException exception)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "Transición no permitida", detail: exception.Message);
        }
    }

    private ObjectResult CashOperationProblem(ArgumentException exception) => Problem(
        statusCode: StatusCodes.Status400BadRequest,
        title: "Operación de caja inválida",
        detail: exception.Message);

    private long GetUserId() => long.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
