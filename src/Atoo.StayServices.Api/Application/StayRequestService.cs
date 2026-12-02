using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Endpoints;
using Atoo.StayServices.Api.Operations;
using Atoo.StayServices.Api.Persistence;
using Atoo.StayServices.Api.Realtime;
using Atoo.StayServices.Api.Stays;
using Microsoft.EntityFrameworkCore;

namespace Atoo.StayServices.Api.Application;

/// <summary>
/// Les demandes du séjour : le voyageur demande, l'hôtel traite, chacun est
/// prévenu en direct.
/// </summary>
/// <remarks>
/// <para>
/// <b>Qui voit quoi.</b> Le voyageur ne voit que SES demandes (identifiant
/// de son compte, lu dans le jeton), l'employé que celles de SON hôtel. Une
/// demande d'un autre est « introuvable », jamais « interdite ».
/// </para>
/// <para>
/// <b>Le service Réservation n'est appelé qu'à la création.</b> C'est là
/// qu'il faut savoir si la réservation est bien au voyageur et s'il est
/// installé. Ensuite, la demande porte l'hôtel et le voyageur : lister,
/// annuler ou traiter marche même si le service Réservation est en panne.
/// </para>
/// </remarks>
public sealed partial class StayRequestService(
    StayServicesDbContext db,
    IStayDirectory stays,
    IRequestNotifier notifier,
    TimeProvider clock,
    StayServicesMetrics metrics,
    ILogger<StayRequestService> logger)
{
    /// <summary>La réception voit les demandes ouvertes, puis celles closes depuis moins de 24 h.</summary>
    public static readonly TimeSpan RecentlyClosed = TimeSpan.FromHours(24);

    /// <summary>
    /// Garde-fou de taille de réponse. Un hôtel n'a jamais autant de demandes
    /// ouvertes à la fois ; si ça arrivait, les plus récentes passent d'abord.
    /// </summary>
    public const int HotelListLimit = 500;

    // =================================================================
    // VOYAGEUR
    // =================================================================

    public async Task<IReadOnlyList<GuestRequestView>> ListForGuestAsync(Guid guestId, string reference, CancellationToken ct)
    {
        var key = StayReference.Key(reference);
        var requests = await db.ServiceRequests.AsNoTracking()
            .Where(r => r.GuestId == guestId && r.ReservationReference == key)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(ct);
        return [.. requests.Select(GuestRequestView.Of)];
    }

    public async Task<GuestRequestView> SubmitAsync(Guid guestId, string reference, string guestToken, SubmitRequestBody body, CancellationToken ct)
    {
        // Saisie vérifiée AVANT d'interroger un autre service : une requête
        // mal formée ne coûte pas un appel réseau.
        var category = RequestRules.ParseCategory(body.Category);

        var stay = await stays.FindForGuestAsync(reference, guestToken, ct)
            ?? throw new RuleException(RuleCode.StayNotFound, "Réservation introuvable.");

        var request = ServiceRequest.Submit(stay, guestId, category, body.Message, clock.GetUtcNow());

        // Deux envois au même instant peuvent dépasser la limite d'une unité :
        // c'est un garde-fou contre l'inondation, pas une règle comptable, et
        // la limite générale de requêtes par compte s'ajoute à lui.
        var pending = await db.ServiceRequests.CountAsync(
            r => r.ReservationReference == request.ReservationReference && r.Status == ServiceStatus.Pending, ct);
        if (pending >= RequestRules.MaxPendingPerStay)
        {
            throw new RuleException(RuleCode.TooManyPendingRequests,
                $"Vous avez déjà {RequestRules.MaxPendingPerStay} demandes en attente. L'hôtel y répond : "
                + "patientez un instant ou appelez la réception.");
        }

        db.ServiceRequests.Add(request);
        await db.SaveChangesAsync(ct);
        metrics.RequestCreated(category);
        await NotifyAsync(request, RequestChange.Created);
        return GuestRequestView.Of(request);
    }

    public Task<GuestRequestView> CancelAsync(Guid guestId, string reference, Guid requestId, CancellationToken ct)
    {
        var key = StayReference.Key(reference);
        return ConflictRetry.RunAsync(db, async () =>
        {
            var request = await db.ServiceRequests
                .SingleOrDefaultAsync(r => r.Id == requestId && r.GuestId == guestId && r.ReservationReference == key, ct)
                ?? throw NotFound();

            request.Cancel(clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            metrics.RequestClosed(request.Status);
            await NotifyAsync(request, RequestChange.Cancelled);
            return GuestRequestView.Of(request);
        });
    }

    // =================================================================
    // HÔTEL
    // =================================================================

    public async Task<IReadOnlyList<HotelRequestView>> ListForHotelAsync(Guid hotelId, CancellationToken ct)
    {
        var since = clock.GetUtcNow() - RecentlyClosed;
        var requests = await db.ServiceRequests.AsNoTracking()
            .Where(r => r.EstablishmentId == hotelId && (r.ClosedAt == null || r.ClosedAt >= since))
            .OrderByDescending(r => r.CreatedAt)
            .Take(HotelListLimit)
            .ToListAsync(ct);
        return [.. requests.Select(HotelRequestView.Of)];
    }

    /// <summary>
    /// Fiche d'une réservation : toutes ses demandes et l'avis du voyageur.
    /// Lue dans nos seules données, filtrées sur l'hôtel de l'employé : une
    /// réservation d'un autre hôtel donne une fiche vide.
    /// </summary>
    public async Task<ReservationFileView> FileAsync(Guid hotelId, string reference, CancellationToken ct)
    {
        var key = StayReference.Key(reference);
        var requests = await db.ServiceRequests.AsNoTracking()
            .Where(r => r.EstablishmentId == hotelId && r.ReservationReference == key)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(ct);
        var feedback = await db.StayFeedbacks.AsNoTracking()
            .SingleOrDefaultAsync(f => f.EstablishmentId == hotelId && f.ReservationReference == key, ct);
        return new ReservationFileView([.. requests.Select(HotelRequestView.Of)], feedback is null ? null : FeedbackView.Of(feedback));
    }

    public Task<HotelRequestView> AcceptAsync(Guid hotelId, Guid employeeId, Guid requestId, AcceptRequestBody body, CancellationToken ct) =>
        HandleAsync(hotelId, requestId, RequestChange.Accepted,
            request => request.Accept(employeeId, body.Note, body.Amount, body.DelayMinutes, body.Assignee, clock.GetUtcNow()), ct);

    public Task<HotelRequestView> StartAsync(Guid hotelId, Guid employeeId, Guid requestId, CancellationToken ct) =>
        HandleAsync(hotelId, requestId, RequestChange.Started, request => request.Start(employeeId, clock.GetUtcNow()), ct);

    public Task<HotelRequestView> CompleteAsync(Guid hotelId, Guid employeeId, Guid requestId, CancellationToken ct) =>
        HandleAsync(hotelId, requestId, RequestChange.Done, request => request.Complete(employeeId, clock.GetUtcNow()), ct);

    public Task<HotelRequestView> DeclineAsync(Guid hotelId, Guid employeeId, Guid requestId, DeclineRequestBody body, CancellationToken ct) =>
        HandleAsync(hotelId, requestId, RequestChange.Declined, request => request.Decline(employeeId, body.Note, clock.GetUtcNow()), ct);

    public Task<HotelRequestView> AssignAsync(Guid hotelId, Guid requestId, AssignRequestBody body, CancellationToken ct) =>
        HandleAsync(hotelId, requestId, RequestChange.Assigned, request => request.AssignTo(body.Assignee), ct);

    /// <summary>
    /// Une action de l'hôtel : relire la demande, appliquer, enregistrer,
    /// prévenir. Si un collègue a agi au même instant, on rejoue sur l'état
    /// à jour et c'est le domaine qui tranche (« déjà acceptée »).
    /// </summary>
    private Task<HotelRequestView> HandleAsync(
        Guid hotelId, Guid requestId, RequestChange change, Action<ServiceRequest> action, CancellationToken ct) =>
        ConflictRetry.RunAsync(db, async () =>
        {
            var request = await db.ServiceRequests
                .SingleOrDefaultAsync(r => r.Id == requestId && r.EstablishmentId == hotelId, ct)
                ?? throw NotFound();

            action(request);
            await db.SaveChangesAsync(ct);
            if (!request.IsOpen)
            {
                metrics.RequestClosed(request.Status);
            }
            await NotifyAsync(request, change);
            return HotelRequestView.Of(request);
        });

    /// <summary>
    /// Le changement est déjà enregistré : une notification qui échoue ne
    /// doit pas le faire passer pour un échec (le client réessaierait une
    /// action déjà faite). On la note dans les journaux, et les applications
    /// relisent l'état à l'ouverture.
    /// </summary>
    private async Task NotifyAsync(ServiceRequest request, RequestChange change)
    {
        try
        {
            await notifier.NotifyAsync(request, change);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            LogNotificationFailed(logger, error, request.Id, change);
        }
    }

    private static RuleException NotFound() => new(RuleCode.RequestNotFound, "Demande introuvable.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notification temps réel non envoyée pour la demande {RequestId} ({Change}).")]
    private static partial void LogNotificationFailed(ILogger logger, Exception error, Guid requestId, RequestChange change);
}
