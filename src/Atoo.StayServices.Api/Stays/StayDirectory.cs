using Atoo.StayServices.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.StayServices.Api.Stays;

/// <summary>
/// Les séjours connus de ce service (table <c>stays</c>, remplie par les
/// messages d'arrivée et de départ). Plus aucun appel réseau : une demande
/// marche même si le service Hébergement est en panne.
/// </summary>
public sealed class StayDirectory(StayServicesDbContext db)
{
    /// <summary>
    /// Le séjour <paramref name="reference"/>, seulement s'il appartient au
    /// voyageur <paramref name="guestId"/> (compte lu dans son jeton).
    /// </summary>
    /// <returns>
    /// <c>null</c> si ce séjour est inconnu (voyageur pas encore arrivé) OU
    /// s'il est à quelqu'un d'autre : les deux cas sont volontairement
    /// confondus, pour qu'un curieux n'apprenne rien des séjours des autres.
    /// </returns>
    public async Task<StayContext?> FindForGuestAsync(string reference, Guid guestId, CancellationToken ct)
    {
        var key = StayReference.Key(reference);
        var stay = await db.Stays.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Reference == key && s.GuestId == guestId, ct);
        return stay?.ToContext();
    }

    /// <summary>
    /// Le séjour <paramref name="reference"/> vu par son hôtel : la réception
    /// saisit une demande pour un client installé (au téléphone, au comptoir),
    /// qu'il ait l'appli ou non (<c>GuestId</c> vide).
    /// </summary>
    /// <returns><c>null</c> si ce séjour est inconnu ou d'un autre hôtel.</returns>
    public async Task<(StayContext Context, Guid? GuestId)?> FindForHotelAsync(string reference, Guid hotelId, CancellationToken ct)
    {
        var key = StayReference.Key(reference);
        var stay = await db.Stays.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Reference == key && s.EstablishmentId == hotelId, ct);
        return stay is null ? null : (stay.ToContext(), stay.GuestId);
    }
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
    /// et « ATOO-2026-1 » désignent la même réservation, elles doivent donner
    /// les mêmes demandes.
    /// </summary>
    public static string Key(string reference) => reference.ToUpperInvariant();

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial System.Text.RegularExpressions.Regex Pattern();
}
