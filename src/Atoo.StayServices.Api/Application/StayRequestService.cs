using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Endpoints;
using Atoo.StayServices.Api.Messaging;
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
/// <b>Le séjour est lu à la création</b>, dans la copie locale tenue par les
/// messages d'Hébergement (<see cref="StayDirectory"/>) : c'est là qu'il faut
/// savoir si la réservation est bien au voyageur et s'il est installé.
/// Aucun appel à un autre service.
/// </para>
/// </remarks>
public sealed partial class StayRequestService(
    StayServicesDbContext db,
    StayDirectory stays,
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

    public async Task<GuestRequestView> SubmitAsync(Guid guestId, string reference, SubmitRequestBody body, CancellationToken ct)
    {
        var category = RequestRules.ParseCategory(body.Category);

        // Séjour inconnu (pas encore arrivé) ou à quelqu'un d'autre : même
        // réponse que « pas encore arrivé ». Le voyageur comprend, le curieux
        // n'apprend rien.
        var stay = await stays.FindForGuestAsync(reference, guestId, ct) ?? throw ServiceRequest.NotInHouse();

        var request = ServiceRequest.Submit(stay.ForRoom(body.Room), guestId, category, body.Message, clock.GetUtcNow());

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

    /// <summary>
    /// Demande prise au téléphone par le réceptionniste virtuel, au nom du
    /// voyageur qui a appelé. Mêmes règles qu'une demande écrite (séjour à
    /// lui, installé, limite des demandes en attente) ; la réception la voit
    /// arriver comme les autres et la valide.
    /// </summary>
    /// <returns>La demande, et vrai si elle vient d'être créée (faux : déjà reçue).</returns>
    public async Task<(GuestRequestView Request, bool Created)> SubmitForCallerAsync(
        string reference, InternalRequestBody body, CancellationToken ct)
    {
        var sourceId = body.SourceId is { } id && id != Guid.Empty
            ? id
            : throw new RuleException(RuleCode.InvalidRequest, "Identifiant de la demande requis.");
        var guestId = body.GuestId is { } guest && guest != Guid.Empty
            ? guest
            : throw new RuleException(RuleCode.InvalidRequest, "Voyageur requis.");

        // Renvoi : la demande existe déjà. Elle n'est rendue que si elle est
        // bien à CE voyageur : un identifiant deviné n'apprend rien.
        var existing = await db.ServiceRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == sourceId, ct);
        if (existing is not null)
        {
            return existing.GuestId == guestId && existing.ReservationReference == StayReference.Key(reference)
                ? (GuestRequestView.Of(existing), false)
                : throw new RuleException(RuleCode.InvalidRequest, "Identifiant de demande déjà utilisé.");
        }

        var category = RequestRules.ParseCategory(body.Category);
        var stay = await stays.FindForGuestAsync(reference, guestId, ct) ?? throw ServiceRequest.NotInHouse();
        var request = ServiceRequest.Submit(stay, guestId, category, body.Message, clock.GetUtcNow(), sourceId);

        var pending = await db.ServiceRequests.CountAsync(
            r => r.ReservationReference == request.ReservationReference && r.Status == ServiceStatus.Pending, ct);
        if (pending >= RequestRules.MaxPendingPerStay)
        {
            throw new RuleException(RuleCode.TooManyPendingRequests,
                $"Ce séjour a déjà {RequestRules.MaxPendingPerStay} demandes en attente.");
        }

        db.ServiceRequests.Add(request);
        await db.SaveChangesAsync(ct);
        metrics.RequestCreated(category);
        await NotifyAsync(request, RequestChange.Created);
        return (GuestRequestView.Of(request), true);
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

    /// <summary>
    /// Le voyageur commande sur la carte de l'hôtel.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Les prix viennent de la carte, jamais de l'appli.</b> L'appli
    /// n'envoie que des services et des quantités ; le prix est lu ici et
    /// figé. Elle envoie aussi le total qu'elle a montré : s'il ne correspond
    /// plus (l'hôtel vient de changer un prix), la commande est refusée
    /// (<c>MENU_CHANGED</c>) et le voyageur revoit le total avant de payer.
    /// </para>
    /// <para>
    /// Une commande ne mêle pas les rubriques : chacune va à son équipe
    /// (l'appli envoie une commande par rubrique).
    /// </para>
    /// </remarks>
    public async Task<GuestRequestView> OrderAsync(Guid guestId, string reference, OrderBody body, CancellationToken ct)
    {
        var lines = body.Items ?? [];
        if (lines.Count == 0)
        {
            throw new RuleException(RuleCode.InvalidOrder, "Choisissez au moins un service.");
        }
        if (lines.Count > MenuRules.MaxLinesPerOrder)
        {
            throw new RuleException(RuleCode.InvalidOrder, $"Une commande compte {MenuRules.MaxLinesPerOrder} services au plus.");
        }
        if (lines.Any(l => l.MenuItemId is null || l.MenuItemId == Guid.Empty || l.Quantity is null)
            || lines.Select(l => l.MenuItemId).Distinct().Count() != lines.Count)
        {
            throw new RuleException(RuleCode.InvalidOrder, "Chaque service apparaît une fois, avec sa quantité.");
        }

        var stay = (await stays.FindForGuestAsync(reference, guestId, ct) ?? throw ServiceRequest.NotInHouse()).ForRoom(body.Room);
        var now = clock.GetUtcNow();

        var ids = lines.Select(l => l.MenuItemId!.Value).ToList();
        var items = await db.MenuItems.AsNoTracking()
            .Where(i => i.EstablishmentId == stay.EstablishmentId && ids.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, ct);

        var ordered = new List<ServiceRequest.OrderedItem>(lines.Count);
        foreach (var line in lines)
        {
            // Service d'un autre hôtel ou supprimé : même réponse, rien n'est révélé.
            if (!items.TryGetValue(line.MenuItemId!.Value, out var item) || !item.IsVisible)
            {
                throw new RuleException(RuleCode.ItemUnavailable,
                    "Un service de votre commande n'est plus proposé. Rouvrez la carte de l'hôtel.");
            }
            if (line.Quantity < 1 || line.Quantity > item.MaxQuantity)
            {
                throw new RuleException(RuleCode.InvalidOrder,
                    $"« {item.Name} » : de 1 à {item.MaxQuantity} à la fois.");
            }
            ordered.Add(new ServiceRequest.OrderedItem(item, line.Quantity!.Value));
        }

        if (ordered.Select(o => o.Item.Section).Distinct(StringComparer.Ordinal).Count() > 1)
        {
            throw new RuleException(RuleCode.InvalidOrder, "Une commande par rubrique : elles vont à des équipes différentes.");
        }

        var booking = ordered.Any(o => o.Item.OnBooking);
        DateTimeOffset? requestedFor = null;
        if (booking)
        {
            if (body.RequestedFor is not { } at || at <= now.AddMinutes(15) || at > now + MenuRules.MaxBookingAhead)
            {
                throw new RuleException(RuleCode.InvalidBookingTime,
                    "Choisissez le jour et l'heure : au moins 15 minutes à l'avance, 30 jours au plus.");
            }
            requestedFor = at;
        }
        var when = requestedFor ?? now;
        var closed = ordered.FirstOrDefault(o => !o.Item.IsAvailableAt(when));
        if (closed is not null)
        {
            throw new RuleException(RuleCode.ItemUnavailable,
                $"« {closed.Item.Name} » se commande de {MenuRules.FormatTime(closed.Item.AvailableFrom)} à {MenuRules.FormatTime(closed.Item.AvailableTo)}.");
        }

        var request = ServiceRequest.Order(stay, guestId, ordered, body.Note, requestedFor, now);
        if (body.ExpectedTotal != request.Amount)
        {
            throw new RuleException(RuleCode.MenuChanged,
                "Les prix de l'hôtel viennent de changer. Vérifiez le nouveau total avant d'envoyer.");
        }

        await EnsurePendingRoomAsync(request.ReservationReference, ct);
        db.ServiceRequests.Add(request);
        await db.SaveChangesAsync(ct);
        metrics.RequestCreated(request.Category);
        await NotifyAsync(request, RequestChange.Created);
        return GuestRequestView.Of(request);
    }

    /// <summary>Le voyageur accepte le prix annoncé par l'hôtel.</summary>
    public Task<GuestRequestView> ApproveAsync(Guid guestId, string reference, Guid requestId, CancellationToken ct)
    {
        var key = StayReference.Key(reference);
        return ConflictRetry.RunAsync(db, async () =>
        {
            var request = await db.ServiceRequests
                .SingleOrDefaultAsync(r => r.Id == requestId && r.GuestId == guestId && r.ReservationReference == key, ct)
                ?? throw NotFound();

            request.ApprovePrice(clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            await NotifyAsync(request, RequestChange.Approved);
            return GuestRequestView.Of(request);
        });
    }

    private async Task EnsurePendingRoomAsync(string reservationKey, CancellationToken ct)
    {
        var pending = await db.ServiceRequests.CountAsync(
            r => r.ReservationReference == reservationKey && r.Status == ServiceStatus.Pending, ct);
        if (pending >= RequestRules.MaxPendingPerStay)
        {
            throw new RuleException(RuleCode.TooManyPendingRequests,
                $"Vous avez déjà {RequestRules.MaxPendingPerStay} demandes en attente. L'hôtel y répond : "
                + "patientez un instant ou appelez la réception.");
        }
    }

    // =================================================================
    // HÔTEL
    // =================================================================

    /// <summary>
    /// La réception saisit une demande pour un client installé (il a appelé ou
    /// est passé au comptoir). Elle suit ensuite le même chemin qu'une demande
    /// faite dans l'appli ; le client la voit dans l'appli s'il en a une.
    /// </summary>
    public async Task<HotelRequestView> SubmitForHotelAsync(Guid hotelId, Guid employeeId, string reference, HotelSubmitRequestBody body, CancellationToken ct)
    {
        var category = RequestRules.ParseCategory(body.Category);
        var found = await stays.FindForHotelAsync(reference, hotelId, ct)
            ?? throw new RuleException(RuleCode.StayNotInHouse, "Ce séjour n'est pas à l'hôtel : enregistrez d'abord l'arrivée du client.");
        if (found.Context.Presence != StayPresence.InHouse)
        {
            throw new RuleException(RuleCode.StayNotInHouse, "Ce client n'est pas installé à l'hôtel : enregistrez d'abord son arrivée.");
        }
        // Sans compte voyageur (réservation au comptoir) : la demande n'appartient à aucun compte de l'appli.
        var request = ServiceRequest.Submit(found.Context.ForRoom(body.Room), found.GuestId ?? Guid.Empty, category, body.Message, clock.GetUtcNow());
        request.EnteredAtDesk(employeeId);
        if (body.Assignee is not null)
        {
            request.AssignTo(body.Assignee);
        }

        var pending = await db.ServiceRequests.CountAsync(
            r => r.ReservationReference == request.ReservationReference && r.Status == ServiceStatus.Pending, ct);
        if (pending >= RequestRules.MaxPendingPerStay)
        {
            throw new RuleException(RuleCode.TooManyPendingRequests,
                $"Ce séjour a déjà {RequestRules.MaxPendingPerStay} demandes en attente.");
        }

        db.ServiceRequests.Add(request);
        await db.SaveChangesAsync(ct);
        metrics.RequestCreated(category);
        await NotifyAsync(request, RequestChange.Created);
        return HotelRequestView.Of(request);
    }

    /// <summary>Les chambres du séjour du voyageur, pour qu'il choisisse où va sa demande.</summary>
    public async Task<IReadOnlyList<string>> RoomsForGuestAsync(Guid guestId, string reference, CancellationToken ct)
    {
        var stay = await stays.FindForGuestAsync(reference, guestId, ct);
        return stay is null || stay.Presence != StayPresence.InHouse ? throw ServiceRequest.NotInHouse() : stay.Rooms;
    }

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
    /// Fiche d'une réservation : toutes ses demandes.
    /// Lue dans nos seules données, filtrées sur l'hôtel de l'employé : une
    /// réservation d'un autre hôtel donne une fiche vide.
    /// L'avis du voyageur n'est jamais montré à l'hôtel : il se lit dans le
    /// back-office Atoo (décision du 10 décembre 2026, confirmée le 18).
    /// <c>feedback</c> reste dans la réponse, toujours vide, pour ne pas
    /// casser une version de Business qui le lit encore.
    /// </summary>
    public async Task<ReservationFileView> FileAsync(Guid hotelId, string reference, CancellationToken ct)
    {
        var key = StayReference.Key(reference);
        var requests = await db.ServiceRequests.AsNoTracking()
            .Where(r => r.EstablishmentId == hotelId && r.ReservationReference == key)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(ct);
        return new ReservationFileView([.. requests.Select(HotelRequestView.Of)], Feedback: null);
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
            // Notification au téléphone du voyageur, dans la même transaction.
            if (GuestPushes.For(request, change, request.Id.ToString(), clock.GetUtcNow()) is { } push)
            {
                db.Outbox.Add(push);
            }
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
