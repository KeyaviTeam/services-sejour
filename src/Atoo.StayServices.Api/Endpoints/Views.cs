using Atoo.StayServices.Api.Domain;

namespace Atoo.StayServices.Api.Endpoints;

// Formes des réponses. Les noms des champs reprennent ceux que les
// applications lisent déjà (publicId, roomCodes…) : elles n'ont qu'à changer
// d'adresse. Rubriques et statuts s'écrivent ROOM_SERVICE, IN_PROGRESS
// (voir SharedSetup, convertisseur JSON).

/// <summary>Une demande vue par le voyageur : rien sur l'organisation interne de l'hôtel.</summary>
public sealed record GuestRequestView(
    Guid PublicId,
    string ReservationReference,
    ServiceCategory Category,
    string CategoryLabel,
    string Message,
    ServiceStatus Status,
    string? RoomCodes,
    string? HotelNote,
    decimal? Amount,
    string Currency,
    int? DelayMinutes,
    DateTimeOffset CreatedAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? DoneAt,
    DateTimeOffset? DeclinedAt,
    DateTimeOffset? CancelledAt)
{
    public static GuestRequestView Of(ServiceRequest r) => new(
        r.Id, r.ReservationReference, r.Category, RequestRules.LabelOf(r.Category), r.Message, r.Status, r.RoomNumber,
        r.HotelNote, r.Amount, RequestRules.Currency, r.DelayMinutes, r.CreatedAt, r.AcceptedAt, r.StartedAt, r.DoneAt,
        r.DeclinedAt, r.CancelledAt);
}

/// <summary>Une demande vue par la réception : avec le nom du voyageur et la personne qui s'en charge.</summary>
public sealed record HotelRequestView(
    Guid PublicId,
    string ReservationReference,
    ServiceCategory Category,
    string CategoryLabel,
    string Message,
    ServiceStatus Status,
    string? RoomCodes,
    string GuestName,
    string? HotelNote,
    decimal? Amount,
    string Currency,
    int? DelayMinutes,
    string? Assignee,
    string Source,
    DateTimeOffset CreatedAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? DoneAt,
    DateTimeOffset? DeclinedAt,
    DateTimeOffset? CancelledAt)
{
    /// <summary>
    /// Toutes les demandes viennent de l'application pour l'instant. « DESK »
    /// (saisie au comptoir) arrivera avec l'endpoint de service à service du
    /// service Réservation.
    /// </summary>
    public const string FromApp = "APP";

    public static HotelRequestView Of(ServiceRequest r) => new(
        r.Id, r.ReservationReference, r.Category, RequestRules.LabelOf(r.Category), r.Message, r.Status, r.RoomNumber,
        r.GuestName, r.HotelNote, r.Amount, RequestRules.Currency, r.DelayMinutes, r.Assignee, FromApp, r.CreatedAt,
        r.AcceptedAt, r.StartedAt, r.DoneAt, r.DeclinedAt, r.CancelledAt);
}

public sealed record FeedbackView(int Rating, string? Comment, DateTimeOffset UpdatedAt)
{
    public static FeedbackView Of(StayFeedback f) => new(f.Rating, f.Comment, f.UpdatedAt);
}

/// <summary>Fiche d'une réservation côté hôtel : ses demandes et l'avis du voyageur.</summary>
public sealed record ReservationFileView(IReadOnlyList<HotelRequestView> Requests, FeedbackView? Feedback);

// Corps des requêtes. Tout est facultatif pour le désérialiseur : c'est le
// domaine qui dit ce qui manque, avec un code clair.

public sealed record SubmitRequestBody(string? Category, string? Message);

public sealed record AcceptRequestBody(string? Note, decimal? Amount, int? DelayMinutes, string? Assignee);

public sealed record DeclineRequestBody(string? Note);

public sealed record AssignRequestBody(string? Assignee);

public sealed record RateStayBody(int? Rating, string? Comment);
