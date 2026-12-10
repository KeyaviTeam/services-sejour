using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Endpoints;
using Microsoft.AspNetCore.SignalR;

namespace Atoo.StayServices.Api.Realtime;

/// <summary>Ce qui vient d'arriver à une demande.</summary>
public enum RequestChange
{
    Created,
    Accepted,
    Started,
    Done,
    Declined,
    Cancelled,
    Assigned,

    /// <summary>Le voyageur a confirmé le prix annoncé par l'hôtel.</summary>
    Approved,

    /// <summary>Le montant est passé (ou n'a pas pu passer) sur la facture du séjour.</summary>
    Billed,
}

/// <summary>Nom de l'événement, tel que les applications l'écoutent.</summary>
public static class RequestEvents
{
    public const string Updated = "ServiceRequestUpdated";
}

public sealed record GuestRequestEvent(RequestChange Change, GuestRequestView Request);

public sealed record HotelRequestEvent(RequestChange Change, HotelRequestView Request);

/// <summary>Prévenir les applications ouvertes. Interface pour enregistrer au lieu d'envoyer, dans les tests.</summary>
public interface IRequestNotifier
{
    Task NotifyAsync(ServiceRequest request, RequestChange change);
}

/// <summary>
/// Envoi par SignalR, à deux groupes seulement : le voyageur de la demande
/// et la réception de SON hôtel. Une notification perdue (application
/// fermée, réseau coupé) ne casse rien : les applications relisent les
/// demandes par l'API à l'ouverture.
/// </summary>
public sealed class SignalRRequestNotifier(IHubContext<StayServicesHub> hub) : IRequestNotifier
{
    public Task NotifyAsync(ServiceRequest request, RequestChange change)
    {
        // Un simple changement de responsable n'intéresse pas le voyageur.
        var toGuest = change is RequestChange.Assigned
            ? Task.CompletedTask
            : hub.Clients.Group(HubGroups.Guest(request.GuestId))
                .SendAsync(RequestEvents.Updated, new GuestRequestEvent(change, GuestRequestView.Of(request)));

        var toHotel = hub.Clients.Group(HubGroups.HotelRequests(request.EstablishmentId))
            .SendAsync(RequestEvents.Updated, new HotelRequestEvent(change, HotelRequestView.Of(request)));

        return Task.WhenAll(toGuest, toHotel);
    }
}
