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

/// <summary>D'où vient une demande : texte libre, ou commande sur la carte de l'hôtel.</summary>
public enum RequestOrigin
{
    Free,
    Menu,
}

/// <summary>
/// Où en est le montant d'une demande terminée avec la facture du séjour
/// (service Facturation).
/// </summary>
public enum BillingStatus
{
    /// <summary>Rien à facturer (pas de montant, ou pas encore livrée).</summary>
    None,

    /// <summary>Livrée : le montant part à la facturation (réessayé jusqu'à réussir).</summary>
    Pending,

    /// <summary>Ajouté au compte du séjour.</summary>
    Billed,

    /// <summary>Le séjour était déjà facturé : la réception doit l'ajouter à la main (après un avoir).</summary>
    FolioClosed,

    /// <summary>Séjour annulé, ou refus définitif : le montant ne sera pas facturé.</summary>
    NotBilled,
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

    public RequestOrigin Origin { get; private set; }

    /// <summary>Employé qui a saisi la demande à la réception ; vide quand le voyageur l'a faite dans l'appli.</summary>
    public Guid? CreatedByEmployeeId { get; private set; }

    /// <summary>La réception a saisi cette demande pour le client (au téléphone, au comptoir).</summary>
    public void EnteredAtDesk(Guid employeeId) => CreatedByEmployeeId = employeeId;

    /// <summary>Services commandés sur la carte, avec leur prix figé ; vide pour une demande libre.</summary>
    public List<ServiceRequestLine> Lines { get; private set; } = [];

    /// <summary>Précision du voyageur sur sa commande (« vers 8 h, sans sucre »).</summary>
    public string? GuestNote { get; private set; }

    /// <summary>Jour et heure choisis par le voyageur, pour un service sur réservation.</summary>
    public DateTimeOffset? RequestedFor { get; private set; }

    /// <summary>
    /// Vrai : l'hôtel a annoncé un prix que le voyageur n'a pas encore confirmé.
    /// Rien n'avance (ni rien ne se facture) avant son accord.
    /// </summary>
    public bool AwaitingGuestApproval { get; private set; }

    public DateTimeOffset? GuestApprovedAt { get; private set; }

    public BillingStatus BillingStatus { get; private set; }
    public int BillingAttempts { get; private set; }
    public DateTimeOffset? BillingNextAttemptAt { get; private set; }
    public string? BillingError { get; private set; }
    public DateTimeOffset? BilledAt { get; private set; }

    /// <summary>La demande attend-elle encore l'hôtel, ou est-elle en cours ?</summary>
    public bool IsOpen => Status is ServiceStatus.Pending or ServiceStatus.Accepted or ServiceStatus.InProgress;

    /// <summary>Commande dont tous les prix viennent de la carte (fixes ou offerts) : l'hôtel ne les change pas.</summary>
    public bool IsPricedByMenu => Origin == RequestOrigin.Menu && Lines.Count > 0 && Lines.All(l => l.UnitPrice is not null);

    /// <summary>Texte court de la commande, pour la facture et les notifications (« Petit-déjeuner ×2, Eau ×1 »).</summary>
    public string Summary(int maxLength = 120)
    {
        var text = Origin == RequestOrigin.Menu && Lines.Count > 0
            ? string.Join(", ", Lines.OrderBy(l => l.Position).Select(l => l.Quantity > 1 ? $"{l.Name} ×{l.Quantity}" : l.Name))
            : Message;
        return text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";
    }

    /// <summary>Refus quand le voyageur n'est pas installé à l'hôtel (ou que le séjour n'est pas le sien).</summary>
    public static RuleException NotInHouse() => new(RuleCode.StayNotInHouse,
        "Les services de l'hôtel s'ouvrent une fois votre arrivée enregistrée à la réception.");

    /// <summary>Le voyageur écrit sa demande. Seul un voyageur installé à l'hôtel peut le faire.</summary>
    /// <param name="id">
    /// Identifiant imposé par l'appelant (demande prise au téléphone par le
    /// réceptionniste virtuel) : un renvoi retrouve la même demande au lieu
    /// d'en créer une seconde. <c>null</c> : identifiant neuf.
    /// </param>
    public static ServiceRequest Submit(StayContext stay, Guid guestId, ServiceCategory category, string? message, DateTimeOffset now, Guid? id = null)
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
            Id = id ?? Guid.CreateVersion7(now),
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

    /// <summary>Une ligne de commande déjà vérifiée (service de la carte, quantité permise).</summary>
    public sealed record OrderedItem(MenuItem Item, int Quantity);

    /// <summary>
    /// Le voyageur commande sur la carte. Les services et quantités ont été
    /// vérifiés par l'appelant contre la carte À JOUR ; les prix sont figés ici.
    /// </summary>
    public static ServiceRequest Order(
        StayContext stay, Guid guestId, IReadOnlyList<OrderedItem> items, string? note, DateTimeOffset? requestedFor, DateTimeOffset now)
    {
        if (stay.Presence != StayPresence.InHouse)
        {
            throw NotInHouse();
        }
        if (items.Count == 0)
        {
            throw new RuleException(RuleCode.InvalidOrder, "Choisissez au moins un service.");
        }

        var request = new ServiceRequest
        {
            Id = Guid.CreateVersion7(now),
            EstablishmentId = stay.EstablishmentId,
            GuestId = guestId,
            ReservationReference = StayReference.Key(stay.Reference),
            GuestName = stay.GuestName,
            RoomNumber = stay.RoomNumber,
            Category = items[0].Item.Category,
            Origin = RequestOrigin.Menu,
            Status = ServiceStatus.Pending,
            GuestNote = MenuRules.Limited(note, MenuRules.GuestNoteMaxLength, RuleCode.InvalidOrder, "La précision"),
            RequestedFor = requestedFor,
            CreatedAt = now,
        };
        for (var i = 0; i < items.Count; i++)
        {
            request.Lines.Add(ServiceRequestLine.Of(items[i].Item, items[i].Quantity, i, now));
        }

        // Le texte de la demande reste rempli : la réception et les anciennes
        // versions des applications le lisent tel quel.
        request.Message = request.Summary(RequestRules.MessageMaxLength);
        // Tous les prix connus : le total est dû à la livraison, sans autre
        // accord. Un service « sur demande » : l'hôtel annoncera le montant.
        request.Amount = request.IsPricedByMenu ? request.Lines.Sum(l => l.Total!.Value) : null;
        return request;
    }

    /// <summary>
    /// L'hôtel prend la demande en charge, avec une précision, un montant et un délai éventuels.
    /// </summary>
    /// <remarks>
    /// <b>Rien sur la facture sans l'accord du voyageur.</b> Un montant vient
    /// soit de la carte (prix vu avant de commander, que la réception ne
    /// change pas), soit de l'hôtel : il doit alors être confirmé par le
    /// voyageur avant que la demande avance.
    /// </remarks>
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
        if (IsPricedByMenu && amount is not null && amount != Amount)
        {
            throw new RuleException(RuleCode.PriceFixedByMenu,
                "Le prix vient de votre carte : le client l'a vu en commandant. Refusez la demande s'il ne convient plus.");
        }

        Status = ServiceStatus.Accepted;
        HotelNote = RequestRules.Optional(note, RequestRules.NoteMaxLength);
        if (!IsPricedByMenu)
        {
            Amount = amount is > 0 ? amount : null;
            AwaitingGuestApproval = Amount is not null;
        }
        DelayMinutes = delayMinutes;
        Assignee = RequestRules.Optional(assignee, RequestRules.AssigneeMaxLength);
        HandledBy = employeeId;
        AcceptedAt = now;
    }

    /// <summary>Le voyageur accepte le prix annoncé par l'hôtel : la demande peut avancer.</summary>
    public void ApprovePrice(DateTimeOffset now)
    {
        RequireStatus("confirmer", ServiceStatus.Accepted);
        if (!AwaitingGuestApproval)
        {
            throw new RuleException(RuleCode.NothingToApprove, "Aucun prix n'attend votre accord pour cette demande.");
        }
        AwaitingGuestApproval = false;
        GuestApprovedAt = now;
    }

    /// <summary>La demande est en cours (commande en préparation, ménage en route).</summary>
    public void Start(Guid employeeId, DateTimeOffset now)
    {
        RequireStatus("commencer", ServiceStatus.Pending, ServiceStatus.Accepted);
        RequireGuestApproval();
        // Commencer sans avoir accepté, c'est accepter de fait.
        AcceptedAt ??= now;
        Status = ServiceStatus.InProgress;
        HandledBy = employeeId;
        StartedAt = now;
    }

    public void Complete(Guid employeeId, DateTimeOffset now)
    {
        RequireStatus("terminer", ServiceStatus.Pending, ServiceStatus.Accepted, ServiceStatus.InProgress);
        RequireGuestApproval();
        Status = ServiceStatus.Done;
        HandledBy = employeeId;
        DoneAt = now;
        ClosedAt = now;
        // Livré : le montant part à la facture du séjour (une demande à 0 FCFA ne s'envoie pas).
        if (Amount is > 0)
        {
            BillingStatus = BillingStatus.Pending;
            BillingNextAttemptAt = now;
        }
    }

    /// <summary>Le montant est sur le compte du séjour.</summary>
    public void MarkBilled(DateTimeOffset now)
    {
        BillingStatus = BillingStatus.Billed;
        BilledAt = now;
        BillingAttempts++;
        BillingNextAttemptAt = null;
        BillingError = null;
    }

    /// <summary>Échec passager : nouvel essai plus tard (de 30 s à 1 h entre deux essais).</summary>
    public void MarkBillingRetry(string error, DateTimeOffset now)
    {
        BillingAttempts++;
        var delay = TimeSpan.FromSeconds(30 * Math.Pow(2, Math.Min(BillingAttempts - 1, 7)));
        BillingNextAttemptAt = now + (delay < TimeSpan.FromHours(1) ? delay : TimeSpan.FromHours(1));
        BillingError = error.Length <= 300 ? error : error[..300];
    }

    /// <summary>Refus définitif : le compte est facturé (la réception s'en charge) ou le séjour annulé.</summary>
    public void MarkBillingStopped(BillingStatus status, string error)
    {
        BillingStatus = status;
        BillingAttempts++;
        BillingNextAttemptAt = null;
        BillingError = error.Length <= 300 ? error : error[..300];
    }

    /// <summary>Rien n'avance tant qu'un prix annoncé par l'hôtel attend l'accord du voyageur.</summary>
    private void RequireGuestApproval()
    {
        if (AwaitingGuestApproval)
        {
            throw new RuleException(RuleCode.AwaitingGuestApproval,
                "Le client n'a pas encore confirmé le prix annoncé : attendez sa réponse dans l'appli.");
        }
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

    /// <summary>
    /// Le voyageur retire sa demande tant que l'hôtel ne l'a pas prise en
    /// charge, ou refuse le prix que l'hôtel vient d'annoncer.
    /// </summary>
    public void Cancel(DateTimeOffset now)
    {
        if (!(Status == ServiceStatus.Accepted && AwaitingGuestApproval))
        {
            RequireStatus("annuler", ServiceStatus.Pending);
        }
        AwaitingGuestApproval = false;
        Status = ServiceStatus.Cancelled;
        CancelledAt = now;
        ClosedAt = now;
    }

    /// <summary>
    /// Le séjour est fini pour le voyageur (heure de départ passée, ou départ
    /// enregistré) : la demande encore ouverte est annulée par le système,
    /// quel que soit son état (en attente, acceptée, en cours). La réception
    /// la voit « annulée ». Rien n'est facturé : seule une demande terminée
    /// part à la facture.
    /// </summary>
    /// <returns>Faux si la demande était déjà close (terminée, refusée, annulée) : rien ne change.</returns>
    public bool CancelAtStayEnd(DateTimeOffset now)
    {
        if (!IsOpen)
        {
            return false;
        }
        AwaitingGuestApproval = false;
        Status = ServiceStatus.Cancelled;
        CancelledAt = now;
        ClosedAt = now;
        return true;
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
