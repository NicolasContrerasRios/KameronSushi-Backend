using System.Text.Json;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Payments;
using KameronSushi.Application.Pos;
using KameronSushi.Infrastructure.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace KameronSushi.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/payments/mercadopago/return")]
public sealed class MercadoPagoReturnController(IOptions<MercadoPagoOptions> optionsAccessor) : ControllerBase
{
    [HttpGet("{result}")]
    public IActionResult ReturnToApp(
        string result,
        [FromQuery(Name = "operation_id")] Guid operationId,
        [FromQuery] bool demo = false)
    {
        if (operationId == Guid.Empty) return BadRequest();
        var normalizedResult = result.ToLowerInvariant() switch
        {
            "success" => "success",
            "pending" => "pending",
            "failure" => "failure",
            _ => null
        };
        if (normalizedResult is null) return NotFound();

        var options = optionsAccessor.Value;
        var demoSuffix = demo ? "&demo=1" : string.Empty;
        return Redirect($"{options.ReturnScheme}://payment/{normalizedResult}?operation_id={operationId:D}{demoSuffix}");
    }
}

[ApiController]
[AllowAnonymous]
[Route("api/customer/payments/mercadopago")]
public sealed class MercadoPagoController(
    IPosStore store,
    ICustomerAppStore customerStore,
    IMercadoPagoClient mercadoPago,
    ILogger<MercadoPagoController>? logger = null) : ControllerBase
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

            var providerOrder = await mercadoPago.CreateOrderAsync(
                new MercadoPagoOrderRequest(
                    request.ClientOrderId,
                    created.OrderNumber ?? checked((int)created.OrderId),
                    created.Total,
                    $"Pedido Kameron Sushi #{created.OrderNumber ?? created.OrderId}",
                    PayerEmail: customer.Email,
                    PayerFirstName: SplitCustomerName(customer.Name).FirstName,
                    PayerLastName: SplitCustomerName(customer.Name).LastName),
                cancellationToken);
            var checkout = await store.SaveMercadoPagoCheckoutAsync(
                new SaveMercadoPagoCheckout(
                    request.ClientOrderId,
                    created.OrderId,
                    providerOrder.OrderId,
                    providerOrder.CheckoutUrl,
                    created.Total),
                customer.CustomerId,
                cancellationToken);
            return Created($"/api/customer/payments/mercadopago/{request.ClientOrderId:D}", checkout with { RemainingPoints = created.RemainingPoints });
        }
        catch (ArgumentException exception) when (exception.Message.StartsWith("WAIT_CONFIRMATION:", StringComparison.Ordinal))
        {
            return Problem(statusCode:409,title:"Tiempo de preparación por confirmar",detail:exception.Message["WAIT_CONFIRMATION:".Length..].Trim(),
                extensions:new Dictionary<string,object?> { ["code"]="WAIT_CONFIRMATION" });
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
        if (checkout is null) return NotFound();

        // El webhook sigue siendo la vía principal. Esta consulta recupera el estado si el
        // webhook se retrasa o Mercado Pago necesita reintentarlo mientras Android consulta.
        if (mercadoPago.IsConfigured && string.Equals(checkout.Status, "pendiente", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var payment = await mercadoPago.GetOrderAsync(checkout.PreferenceId, cancellationToken);
                await store.ProcessMercadoPagoPaymentAsync(
                    new ProcessMercadoPagoPayment(
                        $"poll:{checkout.PreferenceId}:{payment.Status}:{payment.StatusDetail ?? "none"}",
                        "order.poll",
                        payment),
                    cancellationToken);
                checkout = await store.GetMercadoPagoCheckoutAsync(operationId, customer.CustomerId, cancellationToken) ?? checkout;
            }
            catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
            {
                logger?.LogWarning(exception, "No se pudo sincronizar la orden de Mercado Pago {OrderId}; se devolverá el estado guardado.", checkout.PreferenceId);
            }
        }
        return Ok(checkout);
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

    private static (string FirstName, string? LastName) SplitCustomerName(string name)
    {
        var parts = name.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length switch
        {
            0 => ("Cliente", null),
            1 => (parts[0], null),
            _ => (parts[0], parts[1])
        };
    }
}

[ApiController]
[AllowAnonymous]
[Route("api/demo/payments/mercadopago")]
public sealed class MercadoPagoDemoController(IMercadoPagoClient mercadoPago) : ControllerBase
{
    [EnableRateLimiting("customer-orders")]
    [HttpPost("checkout")]
    public async Task<ActionResult<MercadoPagoCheckout>> CreateCheckout(
        DemoMercadoPagoCheckoutRequest request,
        CancellationToken cancellationToken)
    {
        if (!mercadoPago.IsConfigured)
            return Problem(statusCode: 503, title: "Pago de prueba no disponible", detail: "Mercado Pago todavía no está configurado en el servidor.");
        if (!mercadoPago.IsSandbox)
            return NotFound();
        if (request.OperationId == Guid.Empty)
            return BadRequest(new ProblemDetails { Status = 400, Title = "Operación inválida", Detail = "La operación de demostración es obligatoria." });
        if (request.Amount is < 100 or > 200_000)
            return BadRequest(new ProblemDetails { Status = 400, Title = "Monto inválido", Detail = "El total de demostración debe estar entre $100 y $200.000." });
        if (request.DeliveryType is not ("retiro" or "delivery"))
            return BadRequest(new ProblemDetails { Status = 400, Title = "Entrega inválida", Detail = "Selecciona retiro o delivery." });

        try
        {
            var providerOrder = await mercadoPago.CreateOrderAsync(
                new MercadoPagoOrderRequest(
                    request.OperationId,
                    0,
                    request.Amount,
                    "Demostración Kameron Sushi",
                    IsDemo: true),
                cancellationToken);
            return Created(
                $"/api/demo/payments/mercadopago/{request.OperationId:D}",
                new MercadoPagoCheckout(
                    request.OperationId,
                    0,
                    0,
                    request.Amount,
                    request.DeliveryType,
                    providerOrder.OrderId,
                    providerOrder.CheckoutUrl,
                    "pendiente"));
        }
        catch (InvalidOperationException exception)
        {
            return Problem(statusCode: 502, title: "No se pudo iniciar Mercado Pago", detail: exception.Message);
        }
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
        var signatureDataId = Request.Query["data.id"].ToString();
        var dataId = signatureDataId;
        if (string.IsNullOrWhiteSpace(dataId) && body.TryGetProperty("data", out var data) && data.TryGetProperty("id", out var bodyDataId))
            dataId = bodyDataId.ToString();
        if (!mercadoPago.ValidateWebhookSignature(signature, requestId, signatureDataId))
        {
            // Diagnóstico deliberadamente limitado: no registra el secreto,
            // los valores de la firma ni el request-id. Sólo su estructura.
            var signatureSegmentNames = signature
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(segment =>
                {
                    var separator = segment.IndexOf('=');
                    return separator > 0 ? segment[..separator].Trim() : "sin-separador";
                })
                .ToArray();
            logger.LogWarning(
                "Firma Mercado Pago rechazada. SignatureLength={SignatureLength}, Segments={Segments}, " +
                "RequestIdLength={RequestIdLength}, QueryDataIdPresent={QueryDataIdPresent}, BodyDataIdPresent={BodyDataIdPresent}.",
                signature.Length,
                string.Join('|', signatureSegmentNames),
                requestId.Length,
                !string.IsNullOrWhiteSpace(signatureDataId),
                !string.IsNullOrWhiteSpace(dataId));
            return Unauthorized();
        }

        var type = Request.Query["type"].ToString();
        if (string.IsNullOrWhiteSpace(type) && body.TryGetProperty("type", out var bodyType)) type = bodyType.GetString() ?? string.Empty;
        if (!string.Equals(type, "order", StringComparison.OrdinalIgnoreCase)) return Ok();

        var action = body.TryGetProperty("action", out var actionElement) ? actionElement.GetString() : null;
        var notificationId = body.TryGetProperty("id", out var id) ? id.ToString() : requestId;
        var eventId = $"{notificationId}:{action ?? type}";
        try
        {
            var payment = await mercadoPago.GetOrderAsync(dataId, cancellationToken);
            if (payment.ExternalReference.StartsWith("demo_", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogInformation("Pago de demostración {PaymentId} recibido con estado {Status}.", payment.PaymentId, payment.Status);
                return Ok();
            }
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
