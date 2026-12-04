namespace Atoo.StayServices.Api.Stays;

/// <summary>Où en est le voyageur de son séjour, d'après les messages du service Hébergement.</summary>
public enum StayPresence
{
    /// <summary>Pas encore arrivé (aucune arrivée reçue pour ce séjour).</summary>
    NotArrived,

    /// <summary>Arrivée enregistrée par la réception : il est à l'hôtel.</summary>
    InHouse,

    /// <summary>Départ enregistré.</summary>
    Departed,
}

/// <summary>
/// Ce que ce service sait d'un séjour, réduit à ce dont une demande ou un
/// avis a besoin. Lu dans la table <c>stays</c> (<see cref="Domain.Stay"/>).
/// </summary>
/// <param name="Reference">Référence publique de la réservation.</param>
/// <param name="EstablishmentId">Identifiant public de l'hôtel.</param>
/// <param name="GuestName">Nom du voyageur affiché à la réception ; <c>null</c> tant qu'Hébergement ne l'envoie pas.</param>
/// <param name="RoomNumber">Chambres attribuées, pour que l'hôtel sache où aller.</param>
/// <param name="Presence">Arrivé, parti, ou pas encore là.</param>
public sealed record StayContext(
    string Reference,
    Guid EstablishmentId,
    string? GuestName,
    string? RoomNumber,
    StayPresence Presence);
