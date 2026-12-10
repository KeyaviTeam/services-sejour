using System.Globalization;
using System.Text.Json;
using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Persistence;
using Atoo.StayServices.Api.Realtime;

namespace Atoo.StayServices.Api.Messaging;

/// <summary>
/// Les notifications envoyées au voyageur sur son téléphone quand sa demande
/// avance, par la commande <c>notification.send</c> (canal PUSH, modèle
/// <c>free</c>) du service Notification.
/// </summary>
/// <remarks>
/// <para>
/// <b>Écrites dans la même transaction que le changement</b> (outbox) : une
/// demande acceptée a toujours sa notification, et une action annulée par un
/// conflit n'en envoie aucune.
/// </para>
/// <para>
/// Le texte ne contient que ce que le voyageur a lui-même commandé et la
/// réponse de l'hôtel : rien sur l'organisation interne (qui s'en charge).
/// </para>
/// </remarks>
public static class GuestPushes
{
    public const string Type = "notification.send";
    public const int Version = 1;
    public const string Exchange = "atoo.commands";
    public const string RoutingKey = "notification.send.v1";
    public const string Producer = "sejour-service";

    /// <summary>Le message à envoyer pour ce changement, ou <c>null</c> si le voyageur n'a pas à être prévenu.</summary>
    public static OutboxMessage? For(ServiceRequest request, RequestChange change, string correlationId, DateTimeOffset now)
    {
        var what = $"« {request.Summary(60)} »";
        (string Title, string Body)? text = change switch
        {
            RequestChange.Accepted when request.AwaitingGuestApproval =>
                ("Prix annoncé par l'hôtel",
                 $"{what} : {Money(request.Amount)}. Confirmez ou annulez dans l'appli."),
            RequestChange.Accepted =>
                ("Demande acceptée", request.DelayMinutes is { } delay
                    ? $"{what} arrive vers {Clock(now.AddMinutes(delay))}."
                    : request.RequestedFor is { } at
                        ? $"{what} est confirmé pour le {Day(at)}."
                        : $"{what} est pris en charge par l'hôtel."),
            RequestChange.Started => ("C'est en route", $"{what} est en cours."),
            RequestChange.Done => ("C'est fait", request.Amount is > 0
                ? $"{what} : {Money(request.Amount)} ajoutés à votre facture."
                : $"{what} : c'est fait."),
            RequestChange.Declined => ("Demande refusée", $"{what} : {request.HotelNote}"),
            _ => null,
        };
        if (text is null)
        {
            return null;
        }

        var messageId = Guid.CreateVersion7(now);
        var envelope = new
        {
            messageId,
            type = Type,
            version = Version,
            occurredAt = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
            producer = Producer,
            correlationId,
            data = new
            {
                channel = "PUSH",
                recipient = new { subject = request.GuestId, email = (string?)null, phone = (string?)null },
                template = "free",
                locale = "fr",
                variables = new { title = text.Value.Title, body = text.Value.Body, reference = request.ReservationReference },
            },
        };
        return OutboxMessage.Create(messageId, Exchange, RoutingKey, Type, correlationId, JsonSerializer.Serialize(envelope), now);
    }

    /// <summary>
    /// « 11 000 FCFA », espace insécable entre les milliers. Écrit à la main :
    /// le texte ne dépend pas des cultures installées dans l'image.
    /// </summary>
    public static string Money(decimal? amount) =>
        decimal.Truncate(amount ?? 0).ToString("#,0", CultureInfo.InvariantCulture).Replace(',', '\u00A0') + "\u00A0FCFA";

    private static readonly string[] Months = ["janv.", "févr.", "mars", "avr.", "mai", "juin", "juil.", "août", "sept.", "oct.", "nov.", "déc."];

    /// <summary>« 8 h 20 », à l'heure de l'hôtel.</summary>
    private static string Clock(DateTimeOffset instant)
    {
        var time = MenuRules.HotelTime(instant);
        return time.Minute == 0 ? $"{time.Hour} h" : $"{time.Hour} h {time.Minute:00}";
    }

    /// <summary>« 12 déc. à 10 h ».</summary>
    private static string Day(DateTimeOffset instant) =>
        $"{instant.UtcDateTime.Day} {Months[instant.UtcDateTime.Month - 1]} à {Clock(instant)}";
}
