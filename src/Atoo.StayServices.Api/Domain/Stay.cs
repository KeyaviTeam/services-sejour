using Atoo.StayServices.Api.Stays;

namespace Atoo.StayServices.Api.Domain;

/// <summary>
/// Copie locale d'un séjour, tenue à jour par les messages du service
/// Hébergement (<c>stay.checked_in</c>, <c>stay.checked_out</c>). Le service
/// n'appelle plus personne pour savoir si un voyageur est à l'hôtel : il le
/// lit ici.
/// </summary>
/// <remarks>
/// <para>
/// <b>Ordre des messages.</b> RabbitMQ peut livrer un départ avant l'arrivée
/// (renvoi après une panne). Le séjour est donc créé par le premier message
/// reçu, quel qu'il soit, et le départ est définitif : une arrivée reçue
/// après lui complète les chambres mais ne rouvre pas le séjour.
/// </para>
/// <para>
/// <b>Corrections.</b> Une nouvelle arrivée pour la même réservation (chambre
/// changée) remplace la précédente si elle est plus récente
/// (<see cref="CheckInEventAt"/>) ; une plus ancienne, livrée en retard, est ignorée.
/// </para>
/// </remarks>
public sealed class Stay
{
    /// <summary>20 chambres de 20 caractères au plus, séparées par « , » (voir StayEventService).</summary>
    public const int RoomsMaxLength = 500;
    public const int GuestNameMaxLength = 120;

    private Stay()
    {
    }

    /// <summary>Identifiant de la réservation (clé, stable).</summary>
    public Guid ReservationId { get; private set; }

    /// <summary>Référence lisible, en majuscules (<see cref="StayReference.Key"/>) : c'est elle que l'appli envoie.</summary>
    public string Reference { get; private set; } = string.Empty;

    public Guid EstablishmentId { get; private set; }

    /// <summary>Compte Keycloak du voyageur ; <c>null</c> s'il n'a pas de compte (il ne peut alors rien demander par l'appli).</summary>
    public Guid? GuestId { get; private set; }

    /// <summary>Nom affiché à la réception, si Hébergement l'envoie (champ facultatif <c>guestName</c>).</summary>
    public string? GuestName { get; private set; }

    /// <summary>Numéros des chambres attribuées, séparés par des virgules (« 101, 102 »).</summary>
    public string? Rooms { get; private set; }

    public DateTimeOffset? CheckedInAt { get; private set; }
    public DateOnly? CheckOut { get; private set; }
    public DateTimeOffset? CheckedOutAt { get; private set; }

    /// <summary>Instant (<c>occurredAt</c>) de la dernière arrivée appliquée.</summary>
    public DateTimeOffset? CheckInEventAt { get; private set; }

    /// <summary>
    /// Version de ligne (xmin) : deux messages du même séjour traités au même
    /// instant ne s'écrasent pas ; le second échoue, est remis en file et
    /// rejoué sur l'état à jour.
    /// </summary>
    public uint Version { get; private set; }

    public StayPresence Presence =>
        CheckedOutAt is not null ? StayPresence.Departed
        : CheckedInAt is not null ? StayPresence.InHouse
        : StayPresence.NotArrived;

    public StayContext ToContext() => new(Reference, EstablishmentId, GuestName, Rooms, Presence);

    /// <summary>Séjour encore inconnu : créé vide, puis rempli par <see cref="CheckIn"/> ou <see cref="CheckOutAt"/>.</summary>
    public static Stay Open(Guid reservationId, string reference, Guid establishmentId) => new()
    {
        ReservationId = reservationId,
        Reference = StayReference.Key(reference),
        EstablishmentId = establishmentId,
    };

    /// <summary>
    /// Le message parle-t-il bien de CE séjour ? Une réservation ne change ni
    /// de référence ni d'hôtel : sinon c'est un message faux, qu'on n'applique
    /// pas (il part en file d'erreur).
    /// </summary>
    public bool Matches(string reference, Guid establishmentId) =>
        Reference == StayReference.Key(reference) && EstablishmentId == establishmentId;

    /// <summary>Arrivée enregistrée (ou corrigée). Ignorée si une arrivée plus récente est déjà appliquée.</summary>
    public void CheckIn(Guid? guestId, string? guestName, string rooms, DateTimeOffset checkedInAt, DateOnly checkOut, DateTimeOffset occurredAt)
    {
        if (CheckInEventAt is { } applied && occurredAt < applied)
        {
            return;
        }
        GuestId = guestId;
        GuestName = guestName;
        Rooms = rooms;
        CheckedInAt = checkedInAt;
        CheckOut = checkOut;
        CheckInEventAt = occurredAt;
    }

    /// <summary>Départ enregistré : définitif. Un second départ ne change rien.</summary>
    public void CheckOutAt(Guid? guestId, DateTimeOffset checkedOutAt)
    {
        if (CheckedOutAt is not null)
        {
            return;
        }
        // Le compte n'est repris que si l'arrivée n'est pas encore connue.
        GuestId ??= guestId;
        CheckedOutAt = checkedOutAt;
    }
}
