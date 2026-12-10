namespace Atoo.StayServices.Api.Billing;

/// <summary>
/// Envoi des services livrés au service Facturation (route interne
/// <c>/api/v1/internal/billing/stays/{reference}/charges</c>), avec le jeton
/// du compte de service Keycloak <c>sejour-service</c> (droit <c>charges</c>).
/// </summary>
/// <remarks>
/// Sans adresse ni secret (poste de développement, tests), l'envoi est
/// arrêté : les montants restent « à facturer » et partiront dès que la
/// configuration sera là. Le secret vient de l'environnement, jamais d'un fichier.
/// </remarks>
public sealed class BillingOptions
{
    public const string SectionName = "Billing";

    /// <summary>Adresse interne du service Facturation (réseau Docker), par exemple <c>http://facturation:8080</c>.</summary>
    public string BaseUrl { get; set; } = string.Empty;

    public bool IsConfigured(ServiceAccountOptions account) =>
        Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && account.IsConfigured;
}

/// <summary>Compte de service Keycloak (client_credentials) de ce service.</summary>
public sealed class ServiceAccountOptions
{
    public const string SectionName = "ServiceAccount";

    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string TokenUrl { get; set; } = string.Empty;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrEmpty(ClientSecret)
        && Uri.TryCreate(TokenUrl, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http";
}
