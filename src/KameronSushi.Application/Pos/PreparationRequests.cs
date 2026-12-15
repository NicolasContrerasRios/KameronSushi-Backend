using System.Security.Cryptography;
using System.Text.Json;

namespace KameronSushi.Application.Pos;

public sealed record PreparationRequest(Guid RequestId, long CustomerId, string CustomerName,
    string DeliveryType, string Details, decimal Total, string Status, int? MinMinutes,
    int? MaxMinutes, long Version, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);
public sealed record AnswerPreparationRequest(long Version, int MinMinutes, int MaxMinutes, bool Reject = false);
public sealed record DecidePreparationRequest(long Version, bool Accept);

public static class PreparationRules
{
    public static string Fingerprint(CreateCustomerOrder order) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(order with { PaymentMethod = "", PreparationRequestId = null },
            new JsonSerializerOptions(JsonSerializerDefaults.Web))));

    public static void ValidateAnswer(AnswerPreparationRequest answer)
    {
        if (answer.Version < 1 || (!answer.Reject && (answer.MinMinutes < 1 || answer.MaxMinutes > 240 || answer.MinMinutes > answer.MaxMinutes)))
            throw new ArgumentException("Indica un tiempo válido entre 1 y 240 minutos, con máximo mayor o igual al mínimo.");
    }

    public static void EnsureAccepted(PreparationRequest request, long customerId, string expectedHash,
        string actualHash, decimal total, DateTimeOffset now)
    {
        if (request.CustomerId != customerId || request.Status != "aceptada" || request.ExpiresAt <= now ||
            expectedHash != actualHash || request.Total != total)
            throw new ArgumentException("WAIT_CONFIRMATION: Consulta y acepta nuevamente el tiempo de preparación antes de pagar. El pedido o la estimación pueden haber cambiado.");
    }
}
