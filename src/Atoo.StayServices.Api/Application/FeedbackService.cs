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
    IStayDirectory stays,
    TimeProvider clock,
    StayServicesMetrics metrics)
{
    private const int MaxAttempts = 3;

    /// <summary>L'avis du voyageur sur ce séjour, ou <c>null</c> s'il n'en a pas donné.</summary>
    public async Task<FeedbackView?> GetForGuestAsync(Guid guestId, string reference, CancellationToken ct)
    {
        var key = StayReference.Key(reference);
        var feedback = await db.StayFeedbacks.AsNoTracking()
            .SingleOrDefaultAsync(f => f.GuestId == guestId && f.ReservationReference == key, ct);
        return feedback is null ? null : FeedbackView.Of(feedback);
    }

    public async Task<FeedbackView> RateAsync(Guid guestId, string reference, string guestToken, RateStayBody body, CancellationToken ct)
    {
        var rating = body.Rating ?? throw new RuleException(RuleCode.InvalidRating, "Donnez une note de 1 à 5.");

        // Le service Réservation dit si la réservation est au voyageur, et
        // s'il est arrivé : on ne juge pas un séjour qui n'a pas commencé.
        var stay = await stays.FindForGuestAsync(reference, guestToken, ct)
            ?? throw new RuleException(RuleCode.StayNotFound, "Réservation introuvable.");
        var key = StayReference.Key(stay.Reference);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var feedback = await db.StayFeedbacks.SingleOrDefaultAsync(f => f.ReservationReference == key, ct);
                if (feedback is null)
                {
                    feedback = StayFeedback.Create(stay, guestId, rating, body.Comment, clock.GetUtcNow());
                    db.StayFeedbacks.Add(feedback);
                }
                else
                {
                    feedback.Rate(stay, rating, body.Comment, clock.GetUtcNow());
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
