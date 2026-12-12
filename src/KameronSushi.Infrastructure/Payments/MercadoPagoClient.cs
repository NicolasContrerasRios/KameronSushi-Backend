using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KameronSushi.Application.Abstractions;
using KameronSushi.Application.Payments;
using KameronSushi.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace KameronSushi.Infrastructure.Payments;

public sealed class MercadoPagoClient(HttpClient httpClient, IOptions<MercadoPagoOptions> optionsAccessor)
    : IMercadoPagoClient
{
    private readonly MercadoPagoOptions options = optionsAccessor.Value;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(options.AccessToken) &&
        !string.IsNullOrWhiteSpace(options.WebhookSecret) &&
        !string.IsNullOrWhiteSpace(options.WebhookUrl) &&
        Uri.TryCreate(options.PublicBaseUrl, UriKind.Absolute, out var publicBaseUri) &&
        publicBaseUri.Scheme == Uri.UriSchemeHttps;

    public bool IsSandbox => options.UseSandbox;

    public async Task<MercadoPagoOrder> CreateOrderAsync(
        MercadoPagoOrderRequest request,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();
        var operationId = request.OperationId.ToString("D");
        var returnBase = $"{options.PublicBaseUrl.TrimEnd('/')}/api/payments/mercadopago/return";
        var compactOperationId = request.OperationId.ToString("N");
        var externalReference = request.IsDemo ? $"demo_{compactOperationId}" : compactOperationId;
        var paymentDescription = request.IsDemo
            ? request.Description
            : $"APP ANDROID · {request.Description}";
        // ASP.NET Core's bool model binder accepts true/false, not 1/0. The
        // return controller later translates this back to demo=1 for Android.
        var returnSuffix = request.IsDemo ? $"?operation_id={operationId}&demo=true" : $"?operation_id={operationId}";
        var amount = request.Amount.ToString("0.##", CultureInfo.InvariantCulture);
        var payload = new Dictionary<string, object?>
        {
            ["type"] = "online",
            ["processing_mode"] = "manual",
            ["total_amount"] = amount,
            ["external_reference"] = externalReference,
            ["description"] = paymentDescription,
            ["items"] = new[]
            {
                new
                {
                    title = paymentDescription,
                    description = paymentDescription,
                    unit_price = amount,
                    quantity = 1
                }
            },
            ["config"] = new
            {
                statement_descriptor = "KAMERON SUSHI",
                online = new
                {
                    success_url = $"{returnBase}/success{returnSuffix}",
                    pending_url = $"{returnBase}/pending{returnSuffix}",
                    failure_url = $"{returnBase}/failure{returnSuffix}",
                    auto_return = "approved"
                }
            }
        };
        if (!string.IsNullOrWhiteSpace(request.PayerEmail))
        {
            var payer = new Dictionary<string, object?>
            {
                ["email"] = request.PayerEmail.Trim().ToLowerInvariant()
            };
            if (!string.IsNullOrWhiteSpace(request.PayerFirstName))
                payer["first_name"] = request.PayerFirstName.Trim();
            if (!string.IsNullOrWhiteSpace(request.PayerLastName))
                payer["last_name"] = request.PayerLastName.Trim();
            payload["payer"] = payer;
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, "v1/orders")
        {
            Content = JsonContent.Create(payload)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.AccessToken);
        message.Headers.Add("X-Idempotency-Key", operationId);

        using var response = await httpClient.SendAsync(message, cancellationToken);
        var document = await ReadJsonAsync(response, cancellationToken);
        EnsureSuccess(response, document, "crear la orden");

        var root = document.RootElement;
        var orderId = RequiredString(root, "id");
        var checkoutUrl = root.TryGetProperty("checkout_url", out var checkout) ? checkout.GetString() : null;
        if (string.IsNullOrWhiteSpace(checkoutUrl))
            throw new InvalidOperationException("Mercado Pago no devolvió una URL de checkout.");

        return new MercadoPagoOrder(orderId, checkoutUrl);
    }

    public async Task<MercadoPagoPayment> GetOrderAsync(
        string orderId,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();
        if (string.IsNullOrWhiteSpace(orderId))
            throw new ArgumentException("El identificador de la orden es obligatorio.", nameof(orderId));

        using var message = new HttpRequestMessage(HttpMethod.Get, $"v1/orders/{Uri.EscapeDataString(orderId)}");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.AccessToken);
        using var response = await httpClient.SendAsync(message, cancellationToken);
        var document = await ReadJsonAsync(response, cancellationToken);
        EnsureSuccess(response, document, "consultar la orden");

        var root = document.RootElement;
        var normalizedStatus = NormalizeOrderStatus(RequiredString(root, "status"));
        var amount = RequiredDecimal(root, "total_amount");
        var currency = root.TryGetProperty("currency", out _)
            ? RequiredString(root, "currency")
            : RequiredString(root, "currency_id");
        JsonElement? transaction = null;
        if (root.TryGetProperty("transactions", out var transactions) &&
            transactions.TryGetProperty("payments", out var payments) &&
            payments.ValueKind == JsonValueKind.Array)
        {
            foreach (var candidate in payments.EnumerateArray())
            {
                transaction = candidate;
                break;
            }
        }
        // En Orders el identificador estable durante todo el ciclo de vida es el Order ID.
        // Un Payment ID puede no existir todavía en estados pendientes y aparecer después.
        var paymentId = RequiredString(root, "id");
        var statusDetail = transaction is { } transactionValue && transactionValue.TryGetProperty("status_detail", out var transactionDetail)
            ? ValueAsString(transactionDetail)
            : root.TryGetProperty("status_detail", out var orderDetail) ? ValueAsString(orderDetail) : null;
        DateTimeOffset? approvedAt = null;
        if (normalizedStatus == "approved" &&
            root.TryGetProperty("last_updated_date", out var updated) && updated.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(updated.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            approvedAt = parsed;
        }

        return new MercadoPagoPayment(
            paymentId,
            RequiredString(root, "external_reference"),
            amount,
            currency,
            normalizedStatus,
            statusDetail,
            approvedAt);
    }

    public async Task<MercadoPagoRefund> RefundOrderAsync(
        string orderId,
        decimal? amount,
        Guid idempotencyKey,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();
        if (string.IsNullOrWhiteSpace(orderId))
            throw new ArgumentException("El identificador de la orden es obligatorio.", nameof(orderId));
        if (idempotencyKey == Guid.Empty)
            throw new ArgumentException("La clave de idempotencia es obligatoria.", nameof(idempotencyKey));
        if (amount is <= 0 || amount is not null && decimal.Truncate(amount.Value) != amount.Value)
            throw new ArgumentException("El monto del reembolso debe ser un número entero positivo.", nameof(amount));

        string? paymentTransactionId = null;
        if (amount is not null)
        {
            using var getMessage = new HttpRequestMessage(HttpMethod.Get, $"v1/orders/{Uri.EscapeDataString(orderId)}");
            getMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.AccessToken);
            using var getResponse = await httpClient.SendAsync(getMessage, cancellationToken);
            using var getDocument = await ReadJsonAsync(getResponse, cancellationToken);
            EnsureSuccess(getResponse, getDocument, "consultar la orden antes del reembolso");
            paymentTransactionId = FirstPaymentTransactionId(getDocument.RootElement)
                ?? throw new InvalidOperationException("Mercado Pago no devolvió la transacción de pago que se debe reembolsar.");
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, $"v1/orders/{Uri.EscapeDataString(orderId)}/refund");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.AccessToken);
        message.Headers.Add("X-Idempotency-Key", idempotencyKey.ToString("D"));
        if (amount is not null)
        {
            message.Content = JsonContent.Create(new
            {
                transactions = new[]
                {
                    new
                    {
                        id = paymentTransactionId,
                        amount = amount.Value.ToString("0", CultureInfo.InvariantCulture)
                    }
                }
            });
        }

        using var response = await httpClient.SendAsync(message, cancellationToken);
        using var document = await ReadJsonAsync(response, cancellationToken);
        EnsureSuccess(response, document, "reembolsar la orden");

        var root = document.RootElement;
        if (!root.TryGetProperty("transactions", out var transactions) ||
            !transactions.TryGetProperty("refunds", out var refunds) ||
            refunds.ValueKind != JsonValueKind.Array || refunds.GetArrayLength() == 0)
            throw new InvalidOperationException("Mercado Pago confirmó la solicitud, pero no devolvió el detalle del reembolso.");
        var refund = refunds.EnumerateArray().Last();
        return new MercadoPagoRefund(
            RequiredString(root, "id"),
            RequiredString(refund, "id"),
            RequiredString(refund, "transaction_id"),
            RequiredDecimal(refund, "amount"),
            RequiredString(refund, "status"));
    }

    public bool ValidateWebhookSignature(string signature, string requestId, string dataId)
    {
        if (string.IsNullOrWhiteSpace(options.WebhookSecret) ||
            string.IsNullOrWhiteSpace(signature))
        {
            return false;
        }

        string? timestamp = null;
        string? receivedHash = null;
        foreach (var part in signature.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0) continue;
            var name = part[..separator];
            var value = part[(separator + 1)..];
            if (name == "ts") timestamp = value;
            if (name == "v1") receivedHash = value;
        }
        if (string.IsNullOrWhiteSpace(timestamp) || string.IsNullOrWhiteSpace(receivedHash)) return false;

        byte[] received;
        try { received = Convert.FromHexString(receivedHash); }
        catch (FormatException) { return false; }

        var signingKeys = new List<byte[]>
        {
            Encoding.UTF8.GetBytes(options.WebhookSecret)
        };
        // La firma secreta de Mercado Pago se presenta como 64 caracteres
        // hexadecimales. Algunas entregas de Orders la interpretan como los
        // 32 bytes representados, no como los 64 caracteres UTF-8.
        try
        {
            var decodedKey = Convert.FromHexString(options.WebhookSecret);
            if (!decodedKey.AsSpan().SequenceEqual(signingKeys[0])) signingKeys.Add(decodedKey);
        }
        catch (FormatException)
        {
            // Los secretos no hexadecimales siguen usando exclusivamente UTF-8.
        }

        // La documentación general de Mercado Pago indica minúsculas para IDs
        // alfanuméricos. Orders ha enviado también el ID conservando mayúsculas,
        // por lo que comprobamos ambas canonicalizaciones. En ambos casos la
        // solicitud solo se acepta si el HMAC-SHA256 coincide con el secreto.
        if (string.IsNullOrWhiteSpace(dataId)) return SignatureMatches(null);

        return SignatureMatches(dataId.ToLowerInvariant()) ||
               (!string.Equals(dataId, dataId.ToLowerInvariant(), StringComparison.Ordinal) && SignatureMatches(dataId));

        bool SignatureMatches(string? canonicalDataId)
        {
            // Mercado Pago firma únicamente los componentes presentes en la
            // solicitud. Checkout Pro Orders puede enviar data.id sólo en el
            // JSON, sin incluirlo en la query; en ese caso no pertenece al
            // manifiesto aunque se use después para procesar la orden.
            var manifest = string.Empty;
            if (!string.IsNullOrWhiteSpace(canonicalDataId)) manifest += $"id:{canonicalDataId};";
            if (!string.IsNullOrWhiteSpace(requestId)) manifest += $"request-id:{requestId};";
            manifest += $"ts:{timestamp};";
            var manifestBytes = Encoding.UTF8.GetBytes(manifest);
            foreach (var signingKey in signingKeys)
            {
                var expected = HMACSHA256.HashData(signingKey, manifestBytes);
                if (received.Length == expected.Length && CryptographicOperations.FixedTimeEquals(received, expected))
                    return true;
            }
            return false;
        }
    }

    private void EnsureConfigured()
    {
        if (!IsConfigured)
            throw new InvalidOperationException("Mercado Pago no está configurado en el servidor.");
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static void EnsureSuccess(HttpResponseMessage response, JsonDocument document, string operation)
    {
        if (response.IsSuccessStatusCode) return;
        var root = document.RootElement;
        var details = new List<string>();
        AddErrorText(root, "message", details);
        AddErrorText(root, "error", details);
        AddErrorItems(root, "cause", details);
        AddErrorItems(root, "details", details);
        AddErrorItems(root, "errors", details);
        var detail = details.Count > 0
            ? string.Join(" | ", details.Distinct(StringComparer.OrdinalIgnoreCase))
            : response.ReasonPhrase;
        throw new InvalidOperationException($"Mercado Pago rechazó la solicitud al {operation}: {detail}");
    }

    private static void AddErrorText(JsonElement root, string property, ICollection<string> target)
    {
        if (!root.TryGetProperty(property, out var value)) return;
        var text = ValueAsString(value);
        if (!string.IsNullOrWhiteSpace(text)) target.Add(text);
    }

    private static void AddErrorItems(JsonElement root, string property, ICollection<string> target)
    {
        if (!root.TryGetProperty(property, out var values) || values.ValueKind != JsonValueKind.Array) return;
        foreach (var value in values.EnumerateArray())
        {
            if (value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString();
                if (!string.IsNullOrWhiteSpace(text)) target.Add(text);
                continue;
            }
            if (value.ValueKind != JsonValueKind.Object) continue;
            AddErrorText(value, "code", target);
            AddErrorText(value, "message", target);
            AddErrorText(value, "description", target);
            AddErrorText(value, "data", target);
            AddErrorText(value, "path", target);
            AddErrorText(value, "field", target);
        }
    }

    private static string RequiredString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
            throw new InvalidOperationException($"Mercado Pago no devolvió '{property}'.");
        var result = value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        return string.IsNullOrWhiteSpace(result)
            ? throw new InvalidOperationException($"Mercado Pago devolvió '{property}' vacío.")
            : result;
    }

    private static decimal RequiredDecimal(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
            throw new InvalidOperationException($"Mercado Pago no devolvió '{property}'.");
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var numeric)) return numeric;
        if (value.ValueKind == JsonValueKind.String &&
            decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var text)) return text;
        throw new InvalidOperationException($"Mercado Pago devolvió '{property}' con un formato inválido.");
    }

    private static string? FirstPaymentTransactionId(JsonElement root)
    {
        if (!root.TryGetProperty("transactions", out var transactions) ||
            !transactions.TryGetProperty("payments", out var payments) ||
            payments.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var payment in payments.EnumerateArray())
        {
            if (!payment.TryGetProperty("id", out var id)) continue;
            var value = ValueAsString(id);
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }
        return null;
    }

    private static string? ValueAsString(JsonElement value) =>
        value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            ? null
            : value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();

    private static string NormalizeOrderStatus(string status) => status.ToLowerInvariant() switch
    {
        "processed" => "approved",
        "failed" => "rejected",
        "canceled" => "cancelled",
        "refunded" => "refunded",
        "charged_back" => "charged_back",
        _ => "pending"
    };
}
