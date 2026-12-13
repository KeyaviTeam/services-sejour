using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Operations;
using Atoo.StayServices.Api.Persistence;
using Atoo.StayServices.Api.Realtime;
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

/// <summary>Contenu utile de <c>stay.departure_passed</c> : l'heure de départ est passée sans départ enregistré.</summary>
public sealed record StayDeparturePassed(
    Guid ReservationId,
    string Reference,
    Guid EstablishmentId,
    Guid? GuestId,
    DateOnly CheckOut,
    DateTimeOffset DepartureAt);

/// <summary>Contenu utile de <c>stay.extended</c> : l'hôtel prolonge le séjour (départ tardif ou nuits de plus).</summary>
public sealed record StayExtended(
    Guid ReservationId,
    string Reference,
    Guid EstablishmentId,
    Guid? GuestId,
    DateOnly CheckOut,
    DateTimeOffset DepartureAt);

/// <summary>
/// Tient à jour la table <c>stays</c> d'après les messages d'Hébergement.
/// </summary>
/// <remarks>
/// <para>
/// Tout est vérifié AVANT d'écrire : une erreur de contenu lève
/// <see cref="ArgumentException"/>, que le traitement des messages envoie en
/// file d'erreur. Appelé dans la transaction du traitement : rien n'est
/// enregistré si le message échoue.
/// </para>
/// <para>
/// <b>Fin du séjour.</b> Quand le séjour devient « parti » (départ
/// enregistré, ou heure de départ passée), ses demandes encore ouvertes sont
/// annulées dans la même transaction. La réception et le voyageur en sont
/// prévenus en direct APRÈS l'enregistrement (<see cref="NotifyCancelledAsync"/>) :
/// jamais d'annonce pour un changement qui n'a finalement pas eu lieu.
/// </para>
/// </remarks>
public sealed partial class StayEventService(
    StayServicesDbContext db,
    TimeProvider clock,
    IRequestNotifier notifier,
    StayServicesMetrics metrics,
    ILogger<StayEventService> logger)
{
    public const int MaxRooms = 20;
    public const int RoomCodeMaxLength = 20;

    /// <summary>Demandes annulées par le message en cours, à annoncer une fois la transaction validée.</summary>
    private readonly List<ServiceRequest> _cancelled = [];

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
        await CancelOpenRequestsIfOverAsync(stay, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <remarks>
    /// Réservation encore inconnue : le séjour est quand même noté (comme pour
    /// un départ), pour qu'une arrivée livrée en retard ne le rouvre pas.
    /// </remarks>
    public async Task ApplyAsync(StayDeparturePassed lapse, CancellationToken ct)
    {
        var stay = await FindOrOpenAsync(lapse.ReservationId, lapse.Reference, lapse.EstablishmentId, ct);
        if (stay.DepartureHasPassed(lapse.GuestId, lapse.CheckOut, lapse.DepartureAt))
        {
            await CancelOpenRequestsIfOverAsync(stay, ct);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <remarks>
    /// Réservation encore inconnue : la nouvelle heure de départ est notée,
    /// pour qu'une heure passée plus ancienne, livrée ensuite, soit ignorée.
    /// </remarks>
    public async Task ApplyAsync(StayExtended extension, CancellationToken ct)
    {
        var stay = await FindOrOpenAsync(extension.ReservationId, extension.Reference, extension.EstablishmentId, ct);
        stay.Extend(extension.GuestId, extension.CheckOut, extension.DepartureAt);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Annonce en direct (réception et voyageur) les demandes annulées par la
    /// fin du séjour. À appeler une fois la transaction du message validée.
    /// </summary>
    /// <remarks>
    /// Une annonce qui échoue ne remet pas le message en file : l'annulation
    /// est enregistrée, et les applications relisent les demandes à
    /// l'ouverture. Le voyageur ne reçoit pas de notification sur son
    /// téléphone : comme pour une annulation de sa part, il n'y en a pas.
    /// </remarks>
    public async Task NotifyCancelledAsync()
    {
        foreach (var request in _cancelled)
        {
            metrics.RequestClosed(request.Status);
            try
            {
                await notifier.NotifyAsync(request, RequestChange.Cancelled);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                LogNotificationFailed(logger, error, request.Id);
            }
        }
        _cancelled.Clear();
    }

    /// <summary>
    /// Séjour fini pour le voyageur : chaque demande encore ouverte de cette
    /// réservation, dans CET hôtel, est annulée (en attente, acceptée ou en
    /// cours). Les demandes terminées, refusées ou déjà annulées ne bougent pas.
    /// </summary>
    private async Task CancelOpenRequestsIfOverAsync(Stay stay, CancellationToken ct)
    {
        if (stay.Presence != StayPresence.Departed)
        {
            return;
        }
        var open = await db.ServiceRequests
            .Where(r => r.ReservationReference == stay.Reference && r.EstablishmentId == stay.EstablishmentId
                && (r.Status == ServiceStatus.Pending || r.Status == ServiceStatus.Accepted || r.Status == ServiceStatus.InProgress))
            .ToListAsync(ct);
        var now = clock.GetUtcNow();
        _cancelled.AddRange(open.Where(r => r.CancelAtStayEnd(now)));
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notification temps réel non envoyée pour la demande {RequestId} annulée en fin de séjour.")]
    private static partial void LogNotificationFailed(ILogger logger, Exception error, Guid requestId);
}
