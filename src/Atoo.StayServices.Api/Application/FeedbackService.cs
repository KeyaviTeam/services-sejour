using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Endpoints;
using Atoo.StayServices.Api.Operations;
using Atoo.StayServices.Api.Persistence;
using Atoo.StayServices.Api.Stays;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Atoo.StayServices.Api.Application;

/// <summary>Avis du voyageur sur son séjour : un par réservation, le dernier remplace le précédent.</summary>
public sealed class FeedbackService(
    StayServicesDbContext db,
    StayDirectory stays,
    TimeProvider clock,
    StayServicesMetrics metrics)
{
    private const int MaxAttempts = 3;

    /// <summary>Période lue par le back-office : 30 jours par défaut, un an au plus.</summary>
    public const int DefaultDays = 30;
    public const int MaxDays = 365;

    /// <summary>Au plus 1 000 avis par lecture, les plus récents d'abord.</summary>
    public const int MaxListed = 1000;

    /// <summary>
    /// Les avis de la période, tous hôtels ou un seul, pour l'équipe ATOO.
    /// Chaque avis porte ce que le service sait du séjour (nom, chambres,
    /// dates) : le back-office n'a pas à le redemander ailleurs.
    /// </summary>
    public async Task<IReadOnlyList<BackofficeFeedbackView>> ListForBackofficeAsync(int? days, Guid? establishmentId, CancellationToken ct)
    {
        var span = days ?? DefaultDays;
        if (span < 1 || span > MaxDays)
        {
            throw new RuleException(RuleCode.InvalidRequest, $"La période va de 1 à {MaxDays} jours.");
        }
        if (establishmentId == Guid.Empty)
        {
            throw new RuleException(RuleCode.InvalidRequest, "Établissement invalide.");
        }

        var since = clock.GetUtcNow().AddDays(-span);
        var query = db.StayFeedbacks.AsNoTracking().Where(f => f.UpdatedAt >= since);
        if (establishmentId is { } hotel)
        {
            query = query.Where(f => f.EstablishmentId == hotel);
        }

        // Jointure à gauche : un avis reste lisible même si le séjour local a disparu.
        var rows = await (
            from f in query
            join s in db.Stays.AsNoTracking() on f.ReservationReference equals s.Reference into joined
            from s in joined.DefaultIfEmpty()
            orderby f.UpdatedAt descending
            select new
            {
                f.ReservationReference, f.EstablishmentId, f.Rating, f.Comment, f.CreatedAt, f.UpdatedAt,
                GuestName = s == null ? null : s.GuestName,
                Rooms = s == null ? null : s.Rooms,
                CheckedInAt = s == null ? null : s.CheckedInAt,
                CheckOut = s == null ? null : s.CheckOut,
                CheckedOutAt = s == null ? null : s.CheckedOutAt,
                DepartureLapsed = s != null && s.DepartureLapsed,
            })
            .Take(MaxListed)
            .ToListAsync(ct);

        return rows.Select(r => new BackofficeFeedbackView(
            r.ReservationReference, r.EstablishmentId, r.Rating, r.Comment, r.CreatedAt, r.UpdatedAt,
            r.GuestName, r.Rooms, r.CheckedInAt, r.CheckOut,
            // Même règle que Stay.Presence (départ enregistré, ou heure de départ
            // passée) ; un avis n'existe qu'après l'arrivée.
            r.CheckedOutAt is not null || r.DepartureLapsed ? StayPresence.Departed : StayPresence.InHouse)).ToList();
    }

    /// <summary>Taille d'une page de /backoffice/reviews : 50 par défaut, 1 000 au plus.</summary>
    public const int DefaultPageSize = 50;

    /// <summary>
    /// Les avis de la période, en pages (contrat StayReview v1). Le curseur est
    /// opaque pour le front : il peut changer de forme sans le casser.
    /// </summary>
    public async Task<PageView<StayReviewView>> PageForBackofficeAsync(
        int? days, Guid? establishmentId, int? limit, string? cursor, CancellationToken ct)
    {
        var span = days ?? DefaultDays;
        if (span < 1 || span > MaxDays)
        {
            throw new RuleException(RuleCode.InvalidRequest, $"La période va de 1 à {MaxDays} jours.");
        }
        if (establishmentId == Guid.Empty)
        {
            throw new RuleException(RuleCode.InvalidRequest, "Établissement invalide.");
        }
        var size = limit ?? DefaultPageSize;
        if (size < 1 || size > MaxListed)
        {
            throw new RuleException(RuleCode.InvalidRequest, $"Une page va de 1 à {MaxListed} avis.");
        }
        var skip = PageCursor.Read(cursor);

        var since = clock.GetUtcNow().AddDays(-span);
        var query = db.StayFeedbacks.AsNoTracking().Where(f => f.UpdatedAt >= since);
        if (establishmentId is { } hotel)
        {
            query = query.Where(f => f.EstablishmentId == hotel);
        }
        var total = await query.CountAsync(ct);

        var rows = await (
            from f in query
            join s in db.Stays.AsNoTracking() on f.ReservationReference equals s.Reference into joined
            from s in joined.DefaultIfEmpty()
            orderby f.UpdatedAt descending, f.Id descending
            select new { Feedback = f, Stay = s })
            .Skip(skip)
            .Take(size)
            .ToListAsync(ct);

        var items = rows.Select(r => Review(r.Feedback, r.Stay)).ToList();
        var next = skip + items.Count < total ? PageCursor.Write(skip + items.Count) : null;
        return new PageView<StayReviewView>(items, next, total);
    }

    private static StayReviewView Review(StayFeedback f, Stay? s)
    {
        var departedAt = s?.CheckedOutAt ?? (s is { DepartureLapsed: true } ? s.DepartureAt : null);
        return new StayReviewView(
            f.Id, f.Rating, f.Tags, f.Comment,
            departedAt is { } gone && f.UpdatedAt >= gone ? ReviewMoment.After : ReviewMoment.During,
            f.CreatedAt, f.UpdatedAt,
            new ReviewReservationView(
                f.ReservationReference, s?.CheckedInAt, s?.CheckOut,
                (s?.Rooms ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                // Même règle que Stay.Presence ; un avis n'existe qu'après l'arrivée.
                s is not null && (s.CheckedOutAt is not null || s.DepartureLapsed) ? StayPresence.Departed : StayPresence.InHouse),
            new ReviewEstablishmentView(f.EstablishmentId),
            new ReviewGuestView(s?.GuestName));
    }

    /// <summary>L'avis du voyageur sur ce séjour, ou <c>null</c> s'il n'en a pas donné.</summary>
    public async Task<FeedbackView?> GetForGuestAsync(Guid guestId, string reference, CancellationToken ct)
    {
        var key = StayReference.Key(reference);
        var feedback = await db.StayFeedbacks.AsNoTracking()
            .SingleOrDefaultAsync(f => f.GuestId == guestId && f.ReservationReference == key, ct);
        return feedback is null ? null : FeedbackView.Of(feedback);
    }

    public async Task<FeedbackView> RateAsync(Guid guestId, string reference, RateStayBody body, CancellationToken ct)
    {
        var rating = body.Rating ?? throw new RuleException(RuleCode.InvalidRating, "Donnez une note de 1 à 5.");

        // On ne juge pas un séjour qui n'a pas commencé. Séjour inconnu ou à
        // quelqu'un d'autre : même réponse que « pas encore arrivé ».
        var stay = await stays.FindForGuestAsync(reference, guestId, ct) ?? throw StayFeedback.NotStarted();
        var key = StayReference.Key(stay.Reference);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var feedback = await db.StayFeedbacks.SingleOrDefaultAsync(f => f.ReservationReference == key, ct);
                if (feedback is null)
                {
                    feedback = StayFeedback.Create(stay, guestId, rating, body.Comment, clock.GetUtcNow(), body.Tags);
                    db.StayFeedbacks.Add(feedback);
                }
                else
                {
                    feedback.Rate(stay, rating, body.Comment, clock.GetUtcNow(), body.Tags);
                }

                await db.SaveChangesAsync(ct);
                metrics.FeedbackSubmitted();
                return FeedbackView.Of(feedback);
            }
            // Deux envois au même instant (deux téléphones, double appui) :
            // l'un crée l'avis, l'autre bute sur l'index unique ou sur la
            // version. On recommence sur l'état à jour : le second devient
            // une mise à jour, et le dernier arrivé l'emporte.
            catch (DbUpdateException error) when (attempt < MaxAttempts && IsRace(error))
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private static bool IsRace(DbUpdateException error) =>
        error is DbUpdateConcurrencyException
        || error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
