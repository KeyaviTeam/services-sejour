using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Atoo.StayServices.Api.Billing;

/// <summary>Ce que la facturation a répondu pour un service livré.</summary>
public enum ChargeOutcome
{
    /// <summary>Ajouté au compte du séjour (ou déjà ajouté : renvoi).</summary>
    Billed,

    /// <summary>Échec passager (réseau, 5xx, compte pas encore ouvert) : réessayer avec le même identifiant.</summary>
    Retry,

    /// <summary>Le séjour est déjà facturé : la réception s'en charge.</summary>
    FolioClosed,

    /// <summary>Séjour annulé, ou refus qui ne changera pas : ne plus envoyer.</summary>
    Stopped,
}

public sealed record ChargeResult(ChargeOutcome Outcome, string Detail);

/// <summary>Envoi d'un service livré au compte du séjour. Interface pour une doublure dans les tests.</summary>
public interface IBillingClient
{
    bool IsEnabled { get; }

    Task<ChargeResult> ChargeAsync(string reference, Guid sourceId, string description, decimal amount, CancellationToken ct);
}

/// <summary>
/// Appel HTTP à la route interne de la facturation. Sûr à répéter :
/// <c>sourceId</c> est l'identifiant de la demande, la facturation ne
/// l'ajoute qu'une fois.
/// </summary>
public sealed class HttpBillingClient(
    IHttpClientFactory httpClients, ServiceAccountTokens tokens, IOptions<BillingOptions> billing, IOptions<ServiceAccountOptions> account) : IBillingClient
{
    public const string HttpClientName = "billing";

    public bool IsEnabled => billing.Value.IsConfigured(account.Value);

    public async Task<ChargeResult> ChargeAsync(string reference, Guid sourceId, string description, decimal amount, CancellationToken ct)
    {
        var token = await tokens.GetAsync(ct);
        var url = new Uri(new Uri(billing.Value.BaseUrl.TrimEnd('/') + "/"),
            $"api/v1/internal/billing/stays/{Uri.EscapeDataString(reference)}/charges");
        using var message = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(new { sourceId, description, amount = (long)amount }),
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await httpClients.CreateClient(HttpClientName).SendAsync(message, ct);
        if (response.IsSuccessStatusCode)
        {
            return new ChargeResult(ChargeOutcome.Billed, "OK");
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Jeton refusé (expiré entre-temps, secret changé) : on en redemande un au prochain essai.
            tokens.Forget();
        }

        var code = await ErrorCodeAsync(response, ct);
        return (response.StatusCode, code) switch
        {
            (HttpStatusCode.Conflict, "FOLIO_CLOSED") => new(ChargeOutcome.FolioClosed, code),
            (HttpStatusCode.Conflict, "STAY_CANCELLED") => new(ChargeOutcome.Stopped, code),
            // Même identifiant déjà envoyé avec un autre montant : une erreur de
            // notre côté, qu'un nouvel essai ne corrigera pas.
            (HttpStatusCode.Conflict, "IDEMPOTENCY_CONFLICT") => new(ChargeOutcome.Stopped, code),
            (HttpStatusCode.BadRequest, _) => new(ChargeOutcome.Stopped, $"400 {code}"),
            // 404 STAY_NOT_FOUND : réservation pas encore connue de la facturation.
            _ => new(ChargeOutcome.Retry, $"{(int)response.StatusCode} {code}"),
        };
    }

    private static async Task<string> ErrorCodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return document.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
                ? code.GetString() ?? string.Empty
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }
}

/// <summary>
/// Jeton du compte de service (client_credentials), gardé en mémoire jusqu'à
/// une minute avant son expiration. Le secret ne sort jamais dans les journaux.
/// </summary>
public sealed class ServiceAccountTokens(IHttpClientFactory httpClients, IOptions<ServiceAccountOptions> options, TimeProvider clock) : IDisposable
{
    public const string HttpClientName = "keycloak-service-account";

    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _token;
    private DateTimeOffset _expiresAt;

    public async Task<string> GetAsync(CancellationToken ct)
    {
        if (_token is not null && clock.GetUtcNow() < _expiresAt)
        {
            return _token;
        }
        await _lock.WaitAsync(ct);
        try
        {
            if (_token is not null && clock.GetUtcNow() < _expiresAt)
            {
                return _token;
            }
            var account = options.Value;
            using var response = await httpClients.CreateClient(HttpClientName).PostAsync(account.TokenUrl, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = account.ClientId,
                ["client_secret"] = account.ClientSecret,
            }), ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"Keycloak a refusé le jeton du compte de service ({(int)response.StatusCode}).");
            }
            var body = await response.Content.ReadFromJsonAsync<TokenResponse>(ct)
                ?? throw new HttpRequestException("Réponse de Keycloak illisible.");
            _token = body.AccessToken;
            _expiresAt = clock.GetUtcNow().AddSeconds(Math.Max(body.ExpiresIn - 60, 10));
            return _token;
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Forget() => _token = null;

    public void Dispose() => _lock.Dispose();

    private sealed record TokenResponse(
        [property: System.Text.Json.Serialization.JsonPropertyName("access_token")] string AccessToken,
        [property: System.Text.Json.Serialization.JsonPropertyName("expires_in")] int ExpiresIn);
}
