namespace Atoo.StayServices.Api.Stays;

/// <summary>Où en est le voyageur de son séjour, d'après le service Réservation.</summary>
public enum StayPresence
{
    /// <summary>Pas encore arrivé (ou réservation non confirmée, annulée…).</summary>
    NotArrived,

    /// <summary>Arrivée enregistrée par la réception : il est à l'hôtel.</summary>
    InHouse,

    /// <summary>Départ enregistré.</summary>
    Departed,
}

/// <summary>
/// Ce que le service Réservation dit d'un séjour, réduit à ce dont ce service
/// a besoin. Les réservations ne sont pas stockées ici : on les lit au moment
/// d'une demande ou d'un avis.
/// </summary>
/// <param name="Reference">Référence publique de la réservation.</param>
/// <param name="EstablishmentId">Identifiant public de l'hôtel.</param>
/// <param name="GuestName">Nom du voyageur, affiché à la réception.</param>
/// <param name="RoomNumber">Chambre attribuée, pour que l'hôtel sache où aller.</param>
/// <param name="Presence">Arrivé, parti, ou pas encore là.</param>
public sealed record StayContext(
    string Reference,
    Guid EstablishmentId,
    string GuestName,
    string? RoomNumber,
    StayPresence Presence);
