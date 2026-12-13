using Atoo.StayServices.Api.Stays;

namespace Atoo.StayServices.Api.Domain;

/// <summary>
/// Copie locale d'un séjour, tenue à jour par les messages du service
/// Hébergement (<c>stay.checked_in</c>, <c>stay.checked_out</c>,
/// <c>stay.departure_passed</c>, <c>stay.extended</c>). Le service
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
/// <para>
/// <b>Heure de départ passée, prolongation.</b> Quand l'heure de départ est
/// passée sans départ enregistré, le séjour est fini pour le voyageur
/// (<see cref="DepartureLapsed"/>) ; une prolongation le rouvre jusqu'à la
/// nouvelle heure. Les deux messages portent l'heure de départ
/// (<see cref="DepartureAt"/>) : c'est elle qui les ordonne. Un message qui
/// parle d'une heure plus ancienne que celle déjà connue est un renvoi
/// tardif, ignoré. Un départ enregistré (<see cref="CheckedOutAt"/>) reste
/// définitif : aucune prolongation ne le rouvre.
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
    /// Dernière heure de départ connue (<c>departureAt</c> de
    /// <c>stay.departure_passed</c> ou de <c>stay.extended</c>) ; <c>null</c>
    /// tant qu'aucun de ces messages n'est arrivé.
    /// </summary>
    public DateTimeOffset? DepartureAt { get; private set; }

    /// <summary>
    /// Vrai : l'heure <see cref="DepartureAt"/> est passée sans départ
    /// enregistré. Le séjour est fini pour le voyageur (plus de demandes) ;
    /// une prolongation le remet à faux.
    /// </summary>
    public bool DepartureLapsed { get; private set; }

    /// <summary>
    /// Version de ligne (xmin) : deux messages du même séjour traités au même
    /// instant ne s'écrasent pas ; le second échoue, est remis en file et
    /// rejoué sur l'état à jour.
    /// </summary>
    public uint Version { get; private set; }

    /// <remarks>
    /// Heure de départ passée AVANT toute arrivée connue (messages livrés
    /// dans le désordre) : encore « pas arrivé » ; l'arrivée reçue ensuite
    /// donne « parti », jamais « à l'hôtel ».
    /// </remarks>
    public StayPresence Presence =>
        CheckedOutAt is not null ? StayPresence.Departed
        : CheckedInAt is null ? StayPresence.NotArrived
        : DepartureLapsed ? StayPresence.Departed
        : StayPresence.InHouse;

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
        // Une prolongation déjà reçue a reculé le jour de départ : une arrivée
        // (corrigée, ou livrée en retard) ne le ramène pas en arrière.
        CheckOut = DepartureAt is not null && CheckOut is { } known && known > checkOut ? known : checkOut;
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

    /// <summary>
    /// L'heure de départ <paramref name="departureAt"/> est passée sans départ
    /// enregistré : le séjour est fini pour le voyageur.
    /// </summary>
    /// <returns>Faux si le message est ignoré (heure plus ancienne qu'une prolongation déjà reçue).</returns>
    public bool DepartureHasPassed(Guid? guestId, DateOnly checkOut, DateTimeOffset departureAt)
    {
        if (DepartureAt is { } known && departureAt < known)
        {
            return false;
        }
        GuestId ??= guestId;
        CheckOut ??= checkOut;
        DepartureAt = departureAt;
        DepartureLapsed = true;
        return true;
    }

    /// <summary>
    /// L'hôtel prolonge le séjour (départ tardif ou nuits de plus) : il
    /// redevient ouvert jusqu'à la nouvelle heure de départ.
    /// </summary>
    /// <returns>
    /// Faux si le message est ignoré : départ déjà enregistré (définitif), ou
    /// heure qui n'est pas plus tardive que celle déjà connue (renvoi tardif).
    /// </returns>
    public bool Extend(Guid? guestId, DateOnly checkOut, DateTimeOffset departureAt)
    {
        if (CheckedOutAt is not null || (DepartureAt is { } known && departureAt <= known))
        {
            return false;
        }
        GuestId ??= guestId;
        CheckOut = checkOut;
        DepartureAt = departureAt;
        DepartureLapsed = false;
        return true;
    }
}
