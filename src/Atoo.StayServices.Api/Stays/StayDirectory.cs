using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Atoo.StayServices.Api.Operations;
using Microsoft.Extensions.Options;

namespace Atoo.StayServices.Api.Stays;

/// <summary>
/// Accès aux séjours, propriété du service Réservation. Ce service ne stocke
/// aucune réservation : il demande, au moment voulu, ce dont il a besoin.
/// </summary>
public interface IStayDirectory
{
    /// <summary>
    /// Contexte d'un séjour, seulement s'il appartient au voyageur dont on
    /// transmet le jeton. <c>null</c> si la réservation n'existe pas ou n'est
    /// pas la sienne : les deux cas sont volontairement confondus.
    /// </summary>
    /// <exception cref="RuleException">
    /// <see cref="RuleCode.ReservationServiceUnavailable"/> si le service
    /// Réservation ne répond pas, ou répond quelque chose d'inexploitable.
    /// </exception>
    Task<StayContext?> FindForGuestAsync(string reference, string guestAccessToken, CancellationToken cancellationToken);
}

/// <summary>Section de configuration <c>ReservationService</c>.</summary>
public sealed class ReservationServiceOptions
{
    public const string SectionName = "ReservationService";

    /// <summary>Adresse du service Réservation (réseau interne).</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// Chemin de lecture d'une réservation par son voyageur. Le même que pour
    /// le service Communication ; réglable tant que le contrat n'est pas figé.
    /// </summary>
    public string StayPath { get; set; } = "/api/v1/booking/reservations/{reference}";

    /// <summary>
    /// Statuts qui veulent dire « arrivée enregistrée, le voyageur est à
    /// l'hôtel ». À aligner sur les statuts réels du service Réservation.
    /// </summary>
    public string[] InHouseStatuses { get; set; } = ["CHECKED_IN"];

    /// <summary>Statuts qui veulent dire « départ enregistré ».</summary>
    public string[] DepartedStatuses { get; set; } = ["CHECKED_OUT"];

    /// <summary>Au-delà, on répond « service indisponible » plutôt que de laisser le voyageur attendre.</summary>
    public int TimeoutSeconds { get; set; } = 5;
}

/// <summary>
/// Lecture d'un séjour auprès du service Réservation, avec le jeton du
/// voyageur : c'est le service Réservation qui décide si la réservation lui
/// appartient. On ne lui fait pas confiance aveuglément pour autant : toute
/// réponse incohérente est refusée.
/// </summary>
public sealed partial class HttpStayDirectory(
    HttpClient http,
    IOptions<ReservationServiceOptions> options,
    ILogger<HttpStayDirectory> logger,
    StayServicesMetrics metrics) : IStayDirectory
{
    /// <summary>
    /// Ce que le service Réservation renvoie : le même format que pour le
    /// service Communication. Les champs inutiles ici (dates, fuseau) sont ignorés.
    /// </summary>
    internal sealed record StayPayload(
        string? Reference,
        Guid EstablishmentPublicId,
        string? GuestName,
        string? RoomNumber,
        string? Status);

    public async Task<StayContext?> FindForGuestAsync(string reference, string guestAccessToken, CancellationToken cancellationToken)
    {
        // La référence est encodée avant d'entrer dans l'URL : une référence
        // comme « ../admin » ne doit jamais changer le chemin appelé.
        var path = options.Value.StayPath.Replace("{reference}", Uri.EscapeDataString(reference), StringComparison.Ordinal);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", guestAccessToken);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (Exception error) when (error is HttpRequestException || (error is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            LogUnreachable(logger, error);
            throw Unavailable();
        }

        using (response)
        {
            // Inexistante ou appartenant à un autre voyageur : même réponse.
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            {
                return null;
            }

            // 401 alors que NOUS avons accepté ce jeton : les deux services ne
            // partagent pas la même configuration (secret, émetteur). C'est une
            // panne à corriger, pas un voyageur à éconduire.
            if (!response.IsSuccessStatusCode)
            {
                LogUnexpectedStatus(logger, (int)response.StatusCode);
                throw Unavailable();
            }

            StayPayload? payload;
            try
            {
                payload = await response.Content.ReadFromJsonAsync<StayPayload>(cancellationToken);
            }
            catch (JsonException error)
            {
                LogUnreadable(logger, error);
                throw Unavailable();
            }

            return ToStayContext(payload, reference);
        }
    }

    private StayContext ToStayContext(StayPayload? payload, string requestedReference)
    {
        // Une réponse pour une autre réservation que celle demandée, sans
        // hôtel ou sans nom ne doit jamais créer une demande.
        if (payload is null
            || !string.Equals(payload.Reference, requestedReference, StringComparison.OrdinalIgnoreCase)
            || payload.EstablishmentPublicId == Guid.Empty
            || string.IsNullOrWhiteSpace(payload.GuestName))
        {
            LogInconsistent(logger, requestedReference);
            throw Unavailable();
        }

        return new StayContext(
            payload.Reference!,
            payload.EstablishmentPublicId,
            payload.GuestName.Trim(),
            string.IsNullOrWhiteSpace(payload.RoomNumber) ? null : payload.RoomNumber.Trim(),
            PresenceOf(payload.Status));
    }

    /// <summary>Un statut inconnu compte comme « pas encore arrivé » : on n'ouvre rien par défaut.</summary>
    private StayPresence PresenceOf(string? status)
    {
        var settings = options.Value;
        if (settings.InHouseStatuses.Contains(status, StringComparer.OrdinalIgnoreCase))
        {
            return StayPresence.InHouse;
        }
        return settings.DepartedStatuses.Contains(status, StringComparer.OrdinalIgnoreCase)
            ? StayPresence.Departed
            : StayPresence.NotArrived;
    }

    /// <summary>Compte la panne (elle se voit dans les métriques) et la traduit pour le client.</summary>
    private RuleException Unavailable()
    {
        metrics.ReservationServiceFailed();
        return new(RuleCode.ReservationServiceUnavailable, "Le service des réservations ne répond pas. Réessayez dans un instant.");
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Service Réservation injoignable.")]
    private static partial void LogUnreachable(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Service Réservation : statut HTTP inattendu {StatusCode}.")]
    private static partial void LogUnexpectedStatus(ILogger logger, int statusCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Service Réservation : réponse illisible.")]
    private static partial void LogUnreadable(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Service Réservation : réponse incohérente pour la réservation {Reference}.")]
    private static partial void LogInconsistent(ILogger logger, string reference);
}

/// <summary>Format des références de réservation acceptées en entrée.</summary>
public static partial class StayReference
{
    /// <summary>
    /// Lettres, chiffres, tirets et soulignés, 64 caractères au plus. Une
    /// référence hors de ce format est refusée avant d'aller plus loin.
    /// </summary>
    public static bool IsValid(string? reference) => reference is not null && Pattern().IsMatch(reference);

    /// <summary>
    /// Forme enregistrée et comparée en base : en majuscules. « atoo-2026-1 »
    /// et « ATOO-2026-1 » désignent la même réservation (le service
    /// Réservation les confond), elles doivent donner les mêmes demandes.
    /// </summary>
    public static string Key(string reference) => reference.ToUpperInvariant();

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial System.Text.RegularExpressions.Regex Pattern();
}
