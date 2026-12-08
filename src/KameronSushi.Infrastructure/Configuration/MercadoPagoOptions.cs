namespace KameronSushi.Infrastructure.Configuration;

public sealed class MercadoPagoOptions
{
    public const string SectionName = "MercadoPago";

    public string AccessToken { get; init; } = string.Empty;
    public string WebhookSecret { get; init; } = string.Empty;
    public string WebhookUrl { get; init; } = string.Empty;
    public string PublicBaseUrl { get; init; } = string.Empty;
    public string ReturnScheme { get; init; } = "kameronsushi";
    public bool UseSandbox { get; init; } = true;
}
