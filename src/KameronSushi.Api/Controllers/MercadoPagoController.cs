using System.Text.Json;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Payments;
using KameronSushi.Application.Pos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace KameronSushi.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/customer/payments/mercadopago")]
public sealed class MercadoPagoController(
    IPosStore store,
    ICustomerAppStore customerStore,
    IMercadoPagoClient mercadoPago) : ControllerBase
{
    [EnableRateLimiting("customer-orders")]
    [HttpPost("checkout")]
    public async Task<ActionResult<MercadoPagoCheckout>> CreateCheckout(
        CreateCustomerOrder request,
        CancellationToken cancellationToken)
    {
        var customer = await GetCustomerAsync(cancellationToken);
        if (customer is null) return Unauthorized();
        if (!mercadoPago.IsConfigured)
            return Problem(statusCode: 503, title: "Pago en línea no disponible", detail: "Mercado Pago todavía no está configurado en el servidor.");

        try
        {
            var existing = await store.GetMercadoPagoCheckoutAsync(request.ClientOrderId, customer.CustomerId, cancellationToken);
            if (existing is not null) return Ok(existing);

            var created = await store.CreateCustomerOrderAsync(
                request with { PaymentMethod = "mercadopago" },
                customer.CustomerId,
                cancellationToken);
            if (created.Total <= 0)
                return BadRequest(new ProblemDetails { Status = 400, Title = "Monto inválido", Detail = "El pago en línea debe tener un total mayor que cero." });

            var preference = await mercadoPago.CreatePreferenceAsync(
                new MercadoPagoPreferenceRequest(
                    request.ClientOrderId,
                    created.OrderNumber ?? checked((int)created.OrderId),
                    created.Total,
                    $"Pedido Kameron Sushi #{created.OrderNumber ?? created.OrderId}"),
                cancellationToken);
            var checkout = await store.SaveMercadoPagoCheckoutAsync(
                new SaveMercadoPagoCheckout(
                    request.ClientOrderId,
                    created.OrderId,
                    preference.PreferenceId,
                    preference.CheckoutUrl,
                    created.Total),
                customer.CustomerId,
                cancellationToken);
            return Created($"/api/customer/payments/mercadopago/{request.ClientOrderId:D}", checkout with { RemainingPoints = created.RemainingPoints });
        }
        catch (ArgumentException exception) when (exception.Message.StartsWith("LOCAL_CLOSED:", StringComparison.Ordinal))
        {
            return Problem(statusCode: 409, title: "Local cerrado", detail: exception.Message["LOCAL_CLOSED:".Length..].Trim());
        }
        catch (ArgumentException exception)
        {
            return Problem(statusCode: 400, title: "Pedido inválido", detail: exception.Message);
        }
        catch (InvalidOperationException exception)
        {
            return Problem(statusCode: 502, title: "No se pudo iniciar Mercado Pago", detail: exception.Message);
        }
    }

    [HttpGet("{operationId:guid}")]
    public async Task<ActionResult<MercadoPagoCheckout>> GetCheckout(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        var customer = await GetCustomerAsync(cancellationToken);
        if (customer is null) return Unauthorized();
        var checkout = await store.GetMercadoPagoCheckoutAsync(operationId, customer.CustomerId, cancellationToken);
        return checkout is null ? NotFound() : Ok(checkout);
    }

    [EnableRateLimiting("customer-orders")]
    [HttpDelete("{operationId:guid}")]
    public async Task<IActionResult> CancelCheckout(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        var customer = await GetCustomerAsync(cancellationToken);
        if (customer is null) return Unauthorized();
        try
        {
            return await store.CancelMercadoPagoCheckoutAsync(operationId, customer.CustomerId, cancellationToken)
                ? NoContent()
                : NotFound();
        }
        catch (InvalidOperationException exception)
        {
            return Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "El carrito ya no se puede cancelar",
                detail: exception.Message);
        }
    }

    private async Task<KameronSushi.Application.Customers.CustomerProfile?> GetCustomerAsync(CancellationToken cancellationToken)
    {
        var authorization = Request.Headers.Authorization.ToString();
        var token = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? authorization[7..].Trim()
            : null;
        return string.IsNullOrWhiteSpace(token)
            ? null
            : await customerStore.GetSessionCustomerAsync(token, cancellationToken);
    }
}

[ApiController]
[AllowAnonymous]
[Route("api/webhooks/mercadopago")]
public sealed class MercadoPagoWebhookController(
    IPosStore store,
    IMercadoPagoClient mercadoPago,
    ILogger<MercadoPagoWebhookController> logger) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Receive(JsonElement body, CancellationToken cancellationToken)
    {
        var signature = Request.Headers["x-signature"].ToString();
        var requestId = Request.Headers["x-request-id"].ToString();
        var dataId = Request.Query["data.id"].ToString();
        if (string.IsNullOrWhiteSpace(dataId) && body.TryGetProperty("data", out var data) && data.TryGetProperty("id", out var bodyDataId))
            dataId = bodyDataId.ToString();
        if (!mercadoPago.ValidateWebhookSignature(signature, requestId, dataId)) return Unauthorized();

        var type = Request.Query["type"].ToString();
        if (string.IsNullOrWhiteSpace(type) && body.TryGetProperty("type", out var bodyType)) type = bodyType.GetString() ?? string.Empty;
        if (!string.Equals(type, "payment", StringComparison.OrdinalIgnoreCase)) return Ok();

        var eventId = body.TryGetProperty("id", out var id) ? id.ToString() : requestId;
        var action = body.TryGetProperty("action", out var actionElement) ? actionElement.GetString() : null;
        try
        {
            var payment = await mercadoPago.GetPaymentAsync(dataId, cancellationToken);
            await store.ProcessMercadoPagoPaymentAsync(
                new ProcessMercadoPagoPayment(eventId, action ?? type, payment),
                cancellationToken);
            return Ok();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "No se pudo procesar el Webhook de Mercado Pago {PaymentId}.", dataId);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
}
