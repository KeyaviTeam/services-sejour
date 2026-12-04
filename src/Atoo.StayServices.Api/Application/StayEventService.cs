using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Persistence;
using Atoo.StayServices.Api.Stays;
using Microsoft.EntityFrameworkCore;

namespace Atoo.StayServices.Api.Application;

/// <summary>Contenu utile de <c>stay.checked_in</c> : le voyageur est arrivé.</summary>
public sealed record StayCheckedIn(
    Guid ReservationId,
    string Reference,
    Guid EstablishmentId,
    Guid? GuestId,
    string? GuestName,
    IReadOnlyList<string> Rooms,
    DateTimeOffset CheckedInAt,
    DateOnly CheckOut,
    DateTimeOffset OccurredAt);

/// <summary>Contenu utile de <c>stay.checked_out</c> : le voyageur est parti.</summary>
public sealed record StayCheckedOut(
    Guid ReservationId,
    string Reference,
    Guid EstablishmentId,
    Guid? GuestId,
    DateTimeOffset CheckedOutAt);

/// <summary>
/// Tient à jour la table <c>stays</c> d'après les messages d'Hébergement.
/// </summary>
/// <remarks>
/// Tout est vérifié AVANT d'écrire : une erreur de contenu lève
/// <see cref="ArgumentException"/>, que le traitement des messages envoie en
/// file d'erreur. Appelé dans la transaction du traitement : rien n'est
/// enregistré si le message échoue.
/// </remarks>
public sealed class StayEventService(StayServicesDbContext db)
{
    public const int MaxRooms = 20;
    public const int RoomCodeMaxLength = 20;

    public async Task ApplyAsync(StayCheckedIn arrival, CancellationToken ct)
    {
        var rooms = RoomsOf(arrival.Rooms);
        var stay = await FindOrOpenAsync(arrival.ReservationId, arrival.Reference, arrival.EstablishmentId, ct);
        stay.CheckIn(arrival.GuestId, NameOf(arrival.GuestName), rooms, arrival.CheckedInAt, arrival.CheckOut, arrival.OccurredAt);
        await db.SaveChangesAsync(ct);
    }

    public async Task ApplyAsync(StayCheckedOut departure, CancellationToken ct)
    {
        var stay = await FindOrOpenAsync(departure.ReservationId, departure.Reference, departure.EstablishmentId, ct);
        stay.CheckOutAt(departure.GuestId, departure.CheckedOutAt);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Le séjour connu, ou un nouveau si c'est le premier message pour cette réservation.</summary>
    private async Task<Stay> FindOrOpenAsync(Guid reservationId, string reference, Guid establishmentId, CancellationToken ct)
    {
        if (reservationId == Guid.Empty || establishmentId == Guid.Empty)
        {
            throw new ArgumentException("reservationId ou establishmentId vide.");
        }
        if (!StayReference.IsValid(reference))
        {
            throw new ArgumentException("reference hors format.");
        }

        var stay = await db.Stays.SingleOrDefaultAsync(s => s.ReservationId == reservationId, ct);
        if (stay is null)
        {
            // Une référence désigne une seule réservation. Une autre
            // réservation qui la reprend est un message faux : file d'erreur
            // (sinon l'index unique ferait échouer le message en boucle).
            var key = StayReference.Key(reference);
            if (await db.Stays.AnyAsync(s => s.Reference == key, ct))
            {
                throw new ArgumentException("reference déjà portée par une autre réservation.");
            }
            stay = Stay.Open(reservationId, reference, establishmentId);
            db.Stays.Add(stay);
            return stay;
        }
        // Même réservation, autre hôtel ou autre référence : le message ment,
        // on ne déplace pas un séjour (et ses demandes) vers un autre hôtel.
        return stay.Matches(reference, establishmentId)
            ? stay
            : throw new ArgumentException("reference ou establishmentId différent du séjour connu.");
    }

    /// <summary>« 101, 102 » : les numéros affichés, vérifiés (au moins un, courts, sans doublon).</summary>
    private static string RoomsOf(IReadOnlyList<string> codes)
    {
        var cleaned = codes.Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (cleaned.Count == 0 || cleaned.Count > MaxRooms || cleaned.Any(c => c.Length > RoomCodeMaxLength))
        {
            throw new ArgumentException($"rooms : de 1 à {MaxRooms} numéros de {RoomCodeMaxLength} caractères au plus.");
        }
        return string.Join(", ", cleaned);
    }

    /// <summary>Nom facultatif : vide devient absent ; trop long est coupé (c'est un affichage, pas une donnée de référence).</summary>
    private static string? NameOf(string? name)
    {
        var text = name?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length <= Stay.GuestNameMaxLength ? text : text[..Stay.GuestNameMaxLength];
    }
}
