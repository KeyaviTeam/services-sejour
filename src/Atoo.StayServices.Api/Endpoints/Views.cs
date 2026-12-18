using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Stays;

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
    DateTimeOffset? CancelledAt,
    RequestOrigin Origin,
    IReadOnlyList<RequestLineView> Lines,
    string? GuestNote,
    DateTimeOffset? RequestedFor,
    bool AwaitingGuestApproval,
    bool Billed)
{
    public static GuestRequestView Of(ServiceRequest r) => new(
        r.Id, r.ReservationReference, r.Category, RequestRules.LabelOf(r.Category), r.Message, r.Status, r.RoomNumber,
        r.HotelNote, r.Amount, RequestRules.Currency, r.DelayMinutes, r.CreatedAt, r.AcceptedAt, r.StartedAt, r.DoneAt,
        r.DeclinedAt, r.CancelledAt, r.Origin, RequestLineView.Of(r), r.GuestNote, r.RequestedFor, r.AwaitingGuestApproval,
        r.BillingStatus == BillingStatus.Billed);
}

/// <summary>Un service commandé, avec le prix au moment de la commande (<c>null</c> : sur demande).</summary>
public sealed record RequestLineView(Guid MenuItemId, string Name, decimal? UnitPrice, int Quantity, decimal? Total)
{
    public static IReadOnlyList<RequestLineView> Of(ServiceRequest r) =>
        [.. r.Lines.OrderBy(l => l.Position).Select(l => new RequestLineView(l.MenuItemId, l.Name, l.UnitPrice, l.Quantity, l.Total))];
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
    string? GuestName,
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
    DateTimeOffset? CancelledAt,
    RequestOrigin Origin,
    IReadOnlyList<RequestLineView> Lines,
    string? GuestNote,
    DateTimeOffset? RequestedFor,
    bool AwaitingGuestApproval,
    BillingStatus BillingStatus)
{
    /// <summary>Demande faite par le voyageur dans l'application.</summary>
    public const string FromApp = "APP";

    /// <summary>Demande saisie par la réception (téléphone, comptoir).</summary>
    public const string FromDesk = "DESK";

    public static HotelRequestView Of(ServiceRequest r) => new(
        r.Id, r.ReservationReference, r.Category, RequestRules.LabelOf(r.Category), r.Message, r.Status, r.RoomNumber,
        r.GuestName, r.HotelNote, r.Amount, RequestRules.Currency, r.DelayMinutes, r.Assignee, r.CreatedByEmployeeId is null ? FromApp : FromDesk, r.CreatedAt,
        r.AcceptedAt, r.StartedAt, r.DoneAt, r.DeclinedAt, r.CancelledAt, r.Origin, RequestLineView.Of(r), r.GuestNote,
        r.RequestedFor, r.AwaitingGuestApproval, r.BillingStatus);
}

/// <summary>
/// L'avis vu par le voyageur. <c>Tags</c> s'ajoute aux champs d'avant : une
/// appli qui ne le connaît pas l'ignore (contrat atoo-contracts, StayReview v1).
/// </summary>
public sealed record FeedbackView(int Rating, IReadOnlyList<string> Tags, string? Comment, DateTimeOffset UpdatedAt)
{
    public static FeedbackView Of(StayFeedback f) => new(f.Rating, f.Tags, f.Comment, f.UpdatedAt);
}

/// <summary>Une page d'une liste : on y ajoute des champs (compteurs…) sans casser les fronts.</summary>
public sealed record PageView<T>(IReadOnlyList<T> Items, string? NextCursor, int Total);

/// <summary>Moment où l'avis a été donné (dernier envoi) : à l'hôtel, ou après le départ.</summary>
public enum ReviewMoment
{
    During,
    After,
}

/// <summary>
/// Un avis vu par l'équipe ATOO, regroupé par sujet (contrat StayReview v1,
/// atoo-contracts/openapi/sejour.yaml). Un champ nouveau entre dans son groupe ;
/// renommer ou retirer un champ demande une v2.
/// </summary>
public sealed record StayReviewView(
    Guid Id,
    int Rating,
    IReadOnlyList<string> Tags,
    string? Comment,
    ReviewMoment Moment,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    ReviewReservationView Reservation,
    ReviewEstablishmentView Establishment,
    ReviewGuestView Guest);

/// <summary>Ce que le service sait du séjour ; vide si Hébergement ne l'a pas envoyé.</summary>
public sealed record ReviewReservationView(
    string Reference, DateTimeOffset? CheckedInAt, DateOnly? CheckOut, IReadOnlyList<string> Rooms, StayPresence Presence);

/// <summary>L'hôtel ; son nom viendra ici quand le service le connaîtra.</summary>
public sealed record ReviewEstablishmentView(Guid Id);

public sealed record ReviewGuestView(string? DisplayName);

/// <summary>
/// Ancienne forme, gardée pour le back-office déjà en ligne : remplacée par
/// <see cref="StayReviewView"/> (route /backoffice/reviews).
/// Un avis vu par l'équipe ATOO : la note, le commentaire tel qu'envoyé, et
/// ce que le service sait du séjour (nom, chambres, dates, présence). Les
/// champs du séjour sont vides si Hébergement ne les a pas envoyés.
/// </summary>
public sealed record BackofficeFeedbackView(
    string Reference,
    Guid EstablishmentId,
    int Rating,
    string? Comment,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? GuestName,
    string? Rooms,
    DateTimeOffset? CheckedInAt,
    DateOnly? CheckOut,
    StayPresence Presence);

/// <summary>
/// Fiche d'une réservation côté hôtel : ses demandes. <c>Feedback</c> est
/// toujours vide (l'avis ne va pas à l'hôtel) ; le champ partira avec le
/// contrat des services du séjour.
/// </summary>
public sealed record ReservationFileView(IReadOnlyList<HotelRequestView> Requests, FeedbackView? Feedback);

// Corps des requêtes. Tout est facultatif pour le désérialiseur : c'est le
// domaine qui dit ce qui manque, avec un code clair.

/// <param name="Room">Une des chambres du séjour ; vide : toutes (une seule chambre, ou une appli plus ancienne).</param>
public sealed record SubmitRequestBody(string? Category, string? Message, string? Room = null);

/// <summary>Demande saisie par la réception pour un séjour : catégorie, texte, et la personne qui s'en charge (facultatif).</summary>
public sealed record HotelSubmitRequestBody(string? Reference, string? Category, string? Message, string? Assignee, string? Room = null);

/// <summary>
/// Demande envoyée par le réceptionniste virtuel (route interne). <c>SourceId</c>
/// est stable pour une même demande : un renvoi ne crée pas de doublon.
/// </summary>
public sealed record InternalRequestBody(Guid? SourceId, Guid? GuestId, string? Category, string? Message);

/// <summary>
/// Une ligne de la carte pour le réceptionniste virtuel. <c>Category</c> est la
/// rubrique affichée (« Restauration »), <c>PriceKind</c> en majuscules (FIXED, FREE…).
/// </summary>
public sealed record InternalMenuLineView(
    string Category, string Name, string? Description, string PriceKind, decimal? Price, string? AvailableFrom, string? AvailableTo)
{
    public static InternalMenuLineView Of(MenuItem i) => new(
        i.Section, i.Name, i.Description, System.Text.Json.JsonNamingPolicy.SnakeCaseUpper.ConvertName(i.PriceKind.ToString()),
        i.PriceKind == Domain.PriceKind.Free ? 0 : i.Price,
        MenuRules.FormatTime(i.AvailableFrom), MenuRules.FormatTime(i.AvailableTo));
}

public sealed record AcceptRequestBody(string? Note, decimal? Amount, int? DelayMinutes, string? Assignee);

public sealed record DeclineRequestBody(string? Note);

public sealed record AssignRequestBody(string? Assignee);

/// <summary><c>Tags</c> : codes des points cochés (facultatif ; les anciennes applis ne l'envoient pas).</summary>
public sealed record RateStayBody(int? Rating, string? Comment, List<string>? Tags = null);

/// <summary>Une ligne de commande : un service de la carte et sa quantité. Jamais de prix : il est lu dans la carte.</summary>
public sealed record OrderLineBody(Guid? MenuItemId, int? Quantity);

/// <summary>
/// Commande sur la carte. <c>ExpectedTotal</c> : le total que l'appli a
/// montré (<c>null</c> si un service est sur demande) ; s'il ne correspond
/// plus à la carte, la commande est refusée.
/// </summary>
public sealed record OrderBody(IReadOnlyList<OrderLineBody>? Items, string? Note, DateTimeOffset? RequestedFor, decimal? ExpectedTotal, string? Room = null);

/// <summary>Un service de la carte, tel que l'hôtel (ou ATOO) le saisit. Heures au format HH:mm.</summary>
public sealed record MenuItemBody(
    string? Section,
    string? Category,
    string? Name,
    string? Description,
    string? PriceKind,
    decimal? Price,
    int? DelayMinutes,
    bool? OnBooking,
    string? AvailableFrom,
    string? AvailableTo,
    int? MaxQuantity,
    string? Team,
    bool? Offered);

public sealed record ReorderBody(IReadOnlyList<Guid>? Ids);

/// <summary>Un service de la carte vu par l'hôtel : tout, y compris le prix conseillé et s'il est visible.</summary>
public sealed record HotelMenuItemView(
    Guid Id, string Section, ServiceCategory Category, string Name, string? Description, PriceKind PriceKind,
    decimal? Price, decimal? SuggestedPrice, int? DelayMinutes, bool OnBooking, string? AvailableFrom, string? AvailableTo,
    int MaxQuantity, string? Team, bool Offered, bool Visible, bool FromTemplate, int Position, DateTimeOffset UpdatedAt)
{
    public static HotelMenuItemView Of(MenuItem i) => new(
        i.Id, i.Section, i.Category, i.Name, i.Description, i.PriceKind, i.Price, i.SuggestedPrice, i.DelayMinutes, i.OnBooking,
        MenuRules.FormatTime(i.AvailableFrom), MenuRules.FormatTime(i.AvailableTo), i.MaxQuantity, i.Team, i.Offered,
        i.IsVisible, i.TemplateItemId is not null, i.Position, i.UpdatedAt);
}

/// <summary>Un service vu par le voyageur : ce qu'il faut pour choisir, rien de l'organisation de l'hôtel.</summary>
public sealed record GuestMenuItemView(
    Guid Id, string Name, string? Description, PriceKind PriceKind, decimal? Price, int? DelayMinutes, bool OnBooking,
    string? AvailableFrom, string? AvailableTo, bool AvailableNow, int MaxQuantity)
{
    public static GuestMenuItemView Of(MenuItem i, DateTimeOffset now) => new(
        i.Id, i.Name, i.Description, i.PriceKind, i.PriceKind == PriceKind.Free ? 0 : i.Price, i.DelayMinutes, i.OnBooking,
        MenuRules.FormatTime(i.AvailableFrom), MenuRules.FormatTime(i.AvailableTo), i.IsAvailableAt(now), i.MaxQuantity);
}

public sealed record GuestMenuSectionView(string Section, ServiceCategory Category, IReadOnlyList<GuestMenuItemView> Items);

/// <summary>Un service de la carte de départ (back-office ATOO).</summary>
public sealed record TemplateItemView(
    Guid Id, string Section, ServiceCategory Category, string Name, string? Description, PriceKind PriceKind,
    decimal? SuggestedPrice, int? DelayMinutes, bool OnBooking, string? AvailableFrom, string? AvailableTo,
    int MaxQuantity, string? Team, bool DefaultOffered, int Position, DateTimeOffset UpdatedAt)
{
    public static TemplateItemView Of(MenuTemplateItem t) => new(
        t.Id, t.Section, t.Category, t.Name, t.Description, t.PriceKind, t.SuggestedPrice, t.DelayMinutes, t.OnBooking,
        MenuRules.FormatTime(t.AvailableFrom), MenuRules.FormatTime(t.AvailableTo), t.MaxQuantity, t.Team, t.DefaultOffered,
        t.Position, t.UpdatedAt);
}
