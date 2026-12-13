using System.Text.Json;
using Atoo.StayServices.Api.Application;

namespace Atoo.StayServices.Api.Messaging;

// Le contenu (« data ») des messages que le service reçoit, d'après
// atoo-contracts. Seuls les champs UTILES ici sont lus ; les autres sont
// ignorés (règle 6 des contrats : un champ inconnu ne fait jamais échouer).
//
// Chaque message est VÉRIFIÉ avant de toucher à la base : un autre service
// peut avoir un bogue ; celui-ci ne doit pas l'enregistrer.

/// <summary>Lecture et vérification du contenu des messages.</summary>
internal static class MessageData
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // Un champ du contrat marqué non nul qui arrive à null : message invalide.
        RespectNullableAnnotations = true,
        // Un champ du contrat absent : message invalide (règle 5 : tous les champs sont toujours envoyés).
        RespectRequiredConstructorParameters = true,
    };

    public static T Read<T>(MessageEnvelope envelope)
    {
        try
        {
            return envelope.Data.Deserialize<T>(Json) ?? throw new InvalidMessageException("data vide.");
        }
        catch (JsonException error)
        {
            // Le message de JsonException cite le champ fautif, jamais sa valeur.
            throw new InvalidMessageException($"data illisible pour {envelope.Type} : {error.Path}", error);
        }
    }

    public static Guid Id(Guid value, string field) =>
        value != Guid.Empty ? value : throw new InvalidMessageException($"{field} vide.");
}

/// <summary>Une chambre attribuée dans <c>stay.checked_in</c>.</summary>
internal sealed record StayRoomV1(Guid UnitId, string Code);

/// <summary>
/// <c>stay.checked_in</c> v1 : le voyageur est arrivé. <c>guestName</c> n'est
/// pas (encore) dans le contrat : demandé à Hébergement comme champ
/// facultatif. Absent, la réception voit la chambre et la référence.
/// </summary>
internal sealed record StayCheckedInV1(
    Guid ReservationId,
    string Reference,
    Guid EstablishmentId,
    Guid? ClientSubject,
    DateTimeOffset CheckedInAt,
    DateOnly CheckOut,
    StayRoomV1[] Rooms,
    string? GuestName = null)
{
    public StayCheckedIn ToFact(MessageEnvelope envelope) =>
        new(ReservationId, Reference, EstablishmentId, ClientSubject, GuestName,
            [.. Rooms.Select(r => r.Code)], CheckedInAt, CheckOut, envelope.OccurredAt);
}

/// <summary><c>stay.checked_out</c> v1 : le voyageur est parti.</summary>
internal sealed record StayCheckedOutV1(
    Guid ReservationId,
    string Reference,
    Guid EstablishmentId,
    Guid? ClientSubject,
    DateTimeOffset CheckedOutAt)
{
    public StayCheckedOut ToFact() => new(ReservationId, Reference, EstablishmentId, ClientSubject, CheckedOutAt);
}

/// <summary>
/// <c>stay.departure_passed</c> v1 : l'heure de départ est passée sans départ
/// enregistré. Le séjour est fini pour le voyageur ; la réception doit encore
/// valider le départ (<c>stay.checked_out</c> suivra).
/// </summary>
internal sealed record StayDeparturePassedV1(
    Guid ReservationId,
    string Reference,
    Guid EstablishmentId,
    Guid? ClientSubject,
    DateOnly CheckOut,
    DateTimeOffset DepartureAt)
{
    public StayDeparturePassed ToFact() => new(ReservationId, Reference, EstablishmentId, ClientSubject, CheckOut, DepartureAt);
}

/// <summary>
/// <c>stay.extended</c> v1 : le séjour est prolongé (départ tardif ou nuits
/// de plus). Seuls les nouveaux jour et heure de départ servent ici ; les
/// montants sont l'affaire de la facturation.
/// </summary>
internal sealed record StayExtendedV1(
    Guid ReservationId,
    string Reference,
    Guid EstablishmentId,
    Guid? ClientSubject,
    DateOnly CheckOut,
    DateTimeOffset DepartureAt)
{
    public StayExtended ToFact() => new(ReservationId, Reference, EstablishmentId, ClientSubject, CheckOut, DepartureAt);
}

/// <summary><c>staff.access.updated</c> v1 : l'état complet des droits d'une personne sur un hôtel.</summary>
internal sealed record StaffAccessUpdatedV1(Guid EstablishmentId, Guid Subject, bool Owner, string[] Permissions, bool Revoked, long Revision)
{
    public StaffAccessUpdate ToFact() =>
        new(MessageData.Id(EstablishmentId, "establishmentId"), MessageData.Id(Subject, "subject"), Owner, Permissions, Revoked, Revision);
}

/// <summary><c>backoffice.access.updated</c> v1 : l'état complet des droits d'un membre de l'équipe ATOO.</summary>
internal sealed record BackofficeAccessUpdatedV1(Guid Subject, string Role, string[] Permissions, bool Revoked, long Revision)
{
    public BackofficeAccessUpdate ToFact() => new(MessageData.Id(Subject, "subject"), Role, Permissions, Revoked, Revision);
}
