using Atoo.StayServices.Api.Stays;

namespace Atoo.StayServices.Api.Domain;

/// <summary>Ce dont il s'agit ; l'application choisit l'icône d'après lui.</summary>
/// <remarks>
/// Pas de rubrique « Message » : écrire à l'hôtel se fait dans la
/// conversation du séjour (service Communication), pas par une demande.
/// </remarks>
public enum ServiceCategory
{
    RoomService,
    Housekeeping,
    Activity,
    Assistance,
}

/// <summary>
/// Parcours d'une demande :
/// <c>Pending → Accepted → InProgress → Done</c>, ou <c>Declined</c> par
/// l'hôtel, ou <c>Cancelled</c> par le voyageur avant toute prise en charge.
/// </summary>
public enum ServiceStatus
{
    Pending,
    Accepted,
    InProgress,
    Done,
    Declined,
    Cancelled,
}

/// <summary>Limites des demandes, en un seul endroit (le contrat les reprend).</summary>
public static class RequestRules
{
    /// <summary>Texte d'une demande : assez pour « deux serviettes et une bouteille d'eau, chambre 12 ».</summary>
    public const int MessageMaxLength = 500;

    /// <summary>
    /// Demandes en attente au plus par séjour : un clic répété ou une appli
    /// boguée n'inonde pas la réception.
    /// </summary>
    public const int MaxPendingPerStay = 5;

    public const int NoteMaxLength = 255;
    public const int AssigneeMaxLength = 100;

    /// <summary>Délai annoncé : dans la journée.</summary>
    public const int MaxDelayMinutes = 24 * 60;

    /// <summary>
    /// Plafond du montant à régler à la livraison (FCFA). Il ne limite pas
    /// l'hôtel en pratique ; il arrête une faute de frappe (un zéro de trop
    /// annoncé au voyageur).
    /// </summary>
    public const decimal MaxAmount = 10_000_000m;

    /// <summary>Le FCFA n'a pas de centimes : un montant est un nombre entier.</summary>
    public const string Currency = "XOF";

    /// <summary>Libellé affiché, pour les applications qui n'ont pas le leur.</summary>
    public static string LabelOf(ServiceCategory category) => category switch
    {
        ServiceCategory.RoomService => "Commande en chambre",
        ServiceCategory.Housekeeping => "Ménage et linge",
        ServiceCategory.Activity => "Activités",
        ServiceCategory.Assistance => "Assistance",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Rubrique inconnue."),
    };

    /// <summary>Lit la rubrique telle que les applications l'écrivent (<c>ROOM_SERVICE</c>).</summary>
    public static ServiceCategory ParseCategory(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "ROOM_SERVICE" => ServiceCategory.RoomService,
        "HOUSEKEEPING" => ServiceCategory.Housekeeping,
        "ACTIVITY" => ServiceCategory.Activity,
        "ASSISTANCE" => ServiceCategory.Assistance,
        _ => throw new RuleException(RuleCode.InvalidCategory,
            "Type de demande inconnu : ROOM_SERVICE, HOUSEKEEPING, ACTIVITY ou ASSISTANCE."),
    };

    /// <summary>Texte facultatif : espaces retirés, vide devenu <c>null</c>, coupé à la longueur permise.</summary>
    public static string? Optional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }
}

/// <summary>
/// Demande d'un voyageur installé à l'hôtel : commande en chambre, ménage,
/// activité ou assistance.
/// </summary>
/// <remarks>
/// <para>
/// <b>Texte libre, traité par l'hôtel.</b> Le voyageur écrit ce dont il a
/// besoin ; la réception accepte (avec, au besoin, un délai ou un montant à
/// régler à la livraison), passe la demande en cours, puis la termine, ou
/// la refuse en expliquant pourquoi. ATOO n'encaisse rien.
/// </para>
/// <para>
/// Chaque changement d'état est une méthode qui vérifie qu'il est permis :
/// l'état ne se modifie jamais de l'extérieur.
/// </para>
/// </remarks>
public sealed class ServiceRequest
{
    private ServiceRequest()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>Hôtel (identifiant public) : seuls ses employés voient la demande.</summary>
    public Guid EstablishmentId { get; private set; }

    /// <summary>Voyageur (identifiant public de son compte) : seul lui la voit côté client.</summary>
    public Guid GuestId { get; private set; }

    public string ReservationReference { get; private set; } = string.Empty;

    /// <summary>
    /// Nom du voyageur au moment de la demande, pour la réception ; <c>null</c>
    /// tant qu'Hébergement ne l'envoie pas (la réception voit alors la chambre).
    /// </summary>
    public string? GuestName { get; private set; }

    /// <summary>Chambre au moment de la demande, pour savoir où aller.</summary>
    public string? RoomNumber { get; private set; }

    public ServiceCategory Category { get; private set; }
    public string Message { get; private set; } = string.Empty;
    public ServiceStatus Status { get; private set; }

    /// <summary>Précision de l'hôtel à l'acceptation, ou raison du refus.</summary>
    public string? HotelNote { get; private set; }

    /// <summary>Montant à régler à la livraison, indiqué par l'hôtel ; <c>null</c> s'il n'y en a pas.</summary>
    public decimal? Amount { get; private set; }

    /// <summary>Délai annoncé au voyageur, en minutes.</summary>
    public int? DelayMinutes { get; private set; }

    /// <summary>Personne de l'équipe qui s'en charge (nom libre).</summary>
    public string? Assignee { get; private set; }

    /// <summary>Dernier employé (identifiant public) à avoir fait avancer la demande.</summary>
    public Guid? HandledBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? AcceptedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? DoneAt { get; private set; }
    public DateTimeOffset? DeclinedAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }

    /// <summary>
    /// Fin de la demande (terminée, refusée ou annulée) ; <c>null</c> tant
    /// qu'elle est ouverte. Sert à la liste de la réception : « à traiter,
    /// puis les dernières 24 h ».
    /// </summary>
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Version de ligne (xmin) : deux actions simultanées ne s'écrasent pas.</summary>
    public uint Version { get; private set; }

    /// <summary>La demande attend-elle encore l'hôtel, ou est-elle en cours ?</summary>
    public bool IsOpen => Status is ServiceStatus.Pending or ServiceStatus.Accepted or ServiceStatus.InProgress;

    /// <summary>Refus quand le voyageur n'est pas installé à l'hôtel (ou que le séjour n'est pas le sien).</summary>
    public static RuleException NotInHouse() => new(RuleCode.StayNotInHouse,
        "Les services de l'hôtel s'ouvrent une fois votre arrivée enregistrée à la réception.");

    /// <summary>Le voyageur écrit sa demande. Seul un voyageur installé à l'hôtel peut le faire.</summary>
    public static ServiceRequest Submit(StayContext stay, Guid guestId, ServiceCategory category, string? message, DateTimeOffset now)
    {
        if (stay.Presence != StayPresence.InHouse)
        {
            throw NotInHouse();
        }

        var text = message?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            throw new RuleException(RuleCode.RequestEmpty, "Décrivez votre demande.");
        }
        if (text.Length > RequestRules.MessageMaxLength)
        {
            throw new RuleException(RuleCode.RequestTooLong,
                $"Votre demande ne doit pas dépasser {RequestRules.MessageMaxLength} caractères.");
        }

        return new ServiceRequest
        {
            Id = Guid.CreateVersion7(now),
            EstablishmentId = stay.EstablishmentId,
            GuestId = guestId,
            ReservationReference = StayReference.Key(stay.Reference),
            GuestName = stay.GuestName,
            RoomNumber = stay.RoomNumber,
            Category = category,
            Message = text,
            Status = ServiceStatus.Pending,
            CreatedAt = now,
        };
    }

    /// <summary>L'hôtel prend la demande en charge, avec une précision, un montant et un délai éventuels.</summary>
    public void Accept(Guid employeeId, string? note, decimal? amount, int? delayMinutes, string? assignee, DateTimeOffset now)
    {
        RequireStatus("accepter", ServiceStatus.Pending);
        if (amount is { } value && (value < 0 || value > RequestRules.MaxAmount || value != decimal.Truncate(value)))
        {
            throw new RuleException(RuleCode.InvalidAmount,
                "Le montant doit être un nombre entier de francs CFA, positif, sans zéro de trop.");
        }
        if (delayMinutes is < 0 or > RequestRules.MaxDelayMinutes)
        {
            throw new RuleException(RuleCode.InvalidDelay, "Le délai annoncé doit tenir dans la journée.");
        }

        Status = ServiceStatus.Accepted;
        HotelNote = RequestRules.Optional(note, RequestRules.NoteMaxLength);
        Amount = amount;
        DelayMinutes = delayMinutes;
        Assignee = RequestRules.Optional(assignee, RequestRules.AssigneeMaxLength);
        HandledBy = employeeId;
        AcceptedAt = now;
    }

    /// <summary>La demande est en cours (commande en préparation, ménage en route).</summary>
    public void Start(Guid employeeId, DateTimeOffset now)
    {
        RequireStatus("commencer", ServiceStatus.Pending, ServiceStatus.Accepted);
        // Commencer sans avoir accepté, c'est accepter de fait.
        AcceptedAt ??= now;
        Status = ServiceStatus.InProgress;
        HandledBy = employeeId;
        StartedAt = now;
    }

    public void Complete(Guid employeeId, DateTimeOffset now)
    {
        RequireStatus("terminer", ServiceStatus.Pending, ServiceStatus.Accepted, ServiceStatus.InProgress);
        Status = ServiceStatus.Done;
        HandledBy = employeeId;
        DoneAt = now;
        ClosedAt = now;
    }

    /// <summary>L'hôtel refuse, et dit pourquoi : le voyageur ne reste jamais sans explication.</summary>
    public void Decline(Guid employeeId, string? reason, DateTimeOffset now)
    {
        RequireStatus("refuser", ServiceStatus.Pending, ServiceStatus.Accepted);
        var why = RequestRules.Optional(reason, RequestRules.NoteMaxLength)
            ?? throw new RuleException(RuleCode.DeclineReasonRequired,
                "Indiquez au client pourquoi sa demande ne peut pas être satisfaite.");

        Status = ServiceStatus.Declined;
        HotelNote = why;
        HandledBy = employeeId;
        DeclinedAt = now;
        ClosedAt = now;
    }

    /// <summary>Le voyageur retire sa demande tant que l'hôtel ne l'a pas prise en charge.</summary>
    public void Cancel(DateTimeOffset now)
    {
        RequireStatus("annuler", ServiceStatus.Pending);
        Status = ServiceStatus.Cancelled;
        CancelledAt = now;
        ClosedAt = now;
    }

    /// <summary>Confie la demande à quelqu'un de l'équipe (<c>null</c> : plus personne), tant qu'elle est ouverte.</summary>
    public void AssignTo(string? assignee)
    {
        RequireStatus("confier", ServiceStatus.Pending, ServiceStatus.Accepted, ServiceStatus.InProgress);
        Assignee = RequestRules.Optional(assignee, RequestRules.AssigneeMaxLength);
    }

    private void RequireStatus(string action, params ServiceStatus[] allowed)
    {
        if (!allowed.Contains(Status))
        {
            throw new RuleException(RuleCode.RequestStatusConflict,
                $"Impossible de {action} cette demande : elle est déjà {Describe(Status)}.");
        }
    }

    private static string Describe(ServiceStatus status) => status switch
    {
        ServiceStatus.Pending => "en attente",
        ServiceStatus.Accepted => "acceptée",
        ServiceStatus.InProgress => "en cours",
        ServiceStatus.Done => "terminée",
        ServiceStatus.Declined => "refusée",
        ServiceStatus.Cancelled => "annulée",
        _ => status.ToString(),
    };
}
