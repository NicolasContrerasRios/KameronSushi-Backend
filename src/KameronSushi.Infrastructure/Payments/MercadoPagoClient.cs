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
        !string.IsNullOrWhiteSpace(options.WebhookUrl);

    public bool IsSandbox => options.UseSandbox;

    public async Task<MercadoPagoPreference> CreatePreferenceAsync(
        MercadoPagoPreferenceRequest request,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();
        var operationId = request.OperationId.ToString("D");
        var returnBase = $"{options.ReturnScheme}://payment";
        var externalReference = request.IsDemo ? $"demo:{operationId}" : operationId;
        var returnSuffix = request.IsDemo ? $"?operation_id={operationId}&demo=1" : $"?operation_id={operationId}";
        var payload = new
        {
            items = new[]
            {
                new
                {
                    id = operationId,
                    title = request.Description,
                    quantity = 1,
                    currency_id = "CLP",
                    unit_price = request.Amount
                }
            },
            external_reference = externalReference,
            notification_url = options.WebhookUrl,
            back_urls = new
            {
                success = $"{returnBase}/success{returnSuffix}",
                pending = $"{returnBase}/pending{returnSuffix}",
                failure = $"{returnBase}/failure{returnSuffix}"
            },
            auto_return = "approved"
        };

        using var message = new HttpRequestMessage(HttpMethod.Post, "checkout/preferences")
        {
            Content = JsonContent.Create(payload)
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.AccessToken);
        message.Headers.Add("X-Idempotency-Key", operationId);

        using var response = await httpClient.SendAsync(message, cancellationToken);
        var document = await ReadJsonAsync(response, cancellationToken);
        EnsureSuccess(response, document, "crear la preferencia");

        var root = document.RootElement;
        var preferenceId = RequiredString(root, "id");
        var checkoutProperty = options.UseSandbox ? "sandbox_init_point" : "init_point";
        var checkoutUrl = root.TryGetProperty(checkoutProperty, out var selected)
            ? selected.GetString()
            : null;
        checkoutUrl ??= root.TryGetProperty("init_point", out var fallback) ? fallback.GetString() : null;
        if (string.IsNullOrWhiteSpace(checkoutUrl))
            throw new InvalidOperationException("Mercado Pago no devolvió una URL de checkout.");

        return new MercadoPagoPreference(preferenceId, checkoutUrl);
    }

    public async Task<MercadoPagoPayment> GetPaymentAsync(
        string paymentId,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();
        if (string.IsNullOrWhiteSpace(paymentId))
            throw new ArgumentException("El identificador de pago es obligatorio.", nameof(paymentId));

        using var message = new HttpRequestMessage(HttpMethod.Get, $"v1/payments/{Uri.EscapeDataString(paymentId)}");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.AccessToken);
        using var response = await httpClient.SendAsync(message, cancellationToken);
        var document = await ReadJsonAsync(response, cancellationToken);
        EnsureSuccess(response, document, "consultar el pago");

        var root = document.RootElement;
        var amount = root.GetProperty("transaction_amount").GetDecimal();
        DateTimeOffset? approvedAt = null;
        if (root.TryGetProperty("date_approved", out var approved) && approved.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(approved.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            approvedAt = parsed;
        }

        return new MercadoPagoPayment(
            RequiredString(root, "id"),
            RequiredString(root, "external_reference"),
            amount,
            RequiredString(root, "currency_id"),
            RequiredString(root, "status"),
            root.TryGetProperty("status_detail", out var detail) ? detail.GetString() : null,
            approvedAt);
    }

    public bool ValidateWebhookSignature(string signature, string requestId, string dataId)
    {
        if (string.IsNullOrWhiteSpace(options.WebhookSecret) ||
            string.IsNullOrWhiteSpace(signature) ||
            string.IsNullOrWhiteSpace(requestId) ||
            string.IsNullOrWhiteSpace(dataId))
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

        var manifest = $"id:{dataId};request-id:{requestId};ts:{timestamp};";
        var expected = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(options.WebhookSecret),
            Encoding.UTF8.GetBytes(manifest));
        byte[] received;
        try { received = Convert.FromHexString(receivedHash); }
        catch (FormatException) { return false; }
        return received.Length == expected.Length && CryptographicOperations.FixedTimeEquals(received, expected);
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
        var detail = document.RootElement.TryGetProperty("message", out var message)
            ? message.GetString()
            : response.ReasonPhrase;
        throw new InvalidOperationException($"Mercado Pago rechazó la solicitud al {operation}: {detail}");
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
}
