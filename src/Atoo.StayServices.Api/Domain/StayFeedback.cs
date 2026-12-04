using Atoo.StayServices.Api.Stays;

namespace Atoo.StayServices.Api.Domain;

/// <summary>
/// Avis du voyageur sur son séjour : une note de 1 à 5 et un commentaire
/// facultatif. Un seul par réservation ; le dernier remplace le précédent.
/// </summary>
public sealed class StayFeedback
{
    public const int MinRating = 1;
    public const int MaxRating = 5;
    public const int CommentMaxLength = 500;

    private StayFeedback()
    {
    }

    public Guid Id { get; private set; }
    public string ReservationReference { get; private set; } = string.Empty;
    public Guid EstablishmentId { get; private set; }
    public Guid GuestId { get; private set; }
    public int Rating { get; private set; }
    public string? Comment { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Version de ligne (xmin) : deux envois simultanés ne s'écrasent pas.</summary>
    public uint Version { get; private set; }

    /// <summary>Refus avant l'arrivée (ou quand le séjour n'est pas celui du voyageur).</summary>
    public static RuleException NotStarted() => new(RuleCode.StayNotStarted,
        "Vous pourrez donner votre avis une fois arrivé à l'établissement.");

    /// <summary>Premier avis sur ce séjour.</summary>
    public static StayFeedback Create(StayContext stay, Guid guestId, int rating, string? comment, DateTimeOffset now)
    {
        var feedback = new StayFeedback
        {
            Id = Guid.CreateVersion7(now),
            ReservationReference = StayReference.Key(stay.Reference),
            EstablishmentId = stay.EstablishmentId,
            GuestId = guestId,
            CreatedAt = now,
        };
        feedback.Rate(stay, rating, comment, now);
        return feedback;
    }

    /// <summary>
    /// Note le séjour, à partir de l'arrivée (pendant le séjour ou après le
    /// départ) : avant, il n'y a rien à juger.
    /// </summary>
    public void Rate(StayContext stay, int rating, string? comment, DateTimeOffset now)
    {
        if (stay.Presence == StayPresence.NotArrived)
        {
            throw NotStarted();
        }
        if (rating is < MinRating or > MaxRating)
        {
            throw new RuleException(RuleCode.InvalidRating, $"La note va de {MinRating} à {MaxRating}.");
        }

        var text = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (text?.Length > CommentMaxLength)
        {
            // Refusé plutôt que coupé en silence : le voyageur garde la main sur ce qu'il publie.
            throw new RuleException(RuleCode.CommentTooLong,
                $"Votre commentaire ne doit pas dépasser {CommentMaxLength} caractères.");
        }

        Rating = rating;
        Comment = text;
        UpdatedAt = now;
    }
}
