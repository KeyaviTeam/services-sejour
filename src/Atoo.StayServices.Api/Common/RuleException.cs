namespace Atoo.StayServices.Api.Common;

/// <summary>
/// Règle métier enfreinte. Chaque code correspond à un <c>code</c> stable du
/// contrat (docs/contrat-services-sejour.md, « Erreurs »), que les
/// applications lisent pour réagir (message adapté, bouton désactivé…).
/// </summary>
public enum RuleCode
{
    /// <summary>Requête mal formée (référence invalide, champ manquant…).</summary>
    InvalidRequest,

    // Introuvables : volontairement indistincts de « ce n'est pas à vous ».
    // Répondre « existe mais interdit » apprendrait à un curieux qu'une
    // réservation ou une demande existe.
    StayNotFound,
    RequestNotFound,

    /// <summary>Le voyageur n'est pas (ou plus) installé à l'hôtel : pas de demande possible.</summary>
    StayNotInHouse,

    /// <summary>Avis impossible avant l'arrivée.</summary>
    StayNotStarted,

    /// <summary>L'action ne correspond plus à l'état de la demande (déjà acceptée, déjà terminée…).</summary>
    RequestStatusConflict,

    // Saisie.
    InvalidCategory,
    RequestEmpty,
    RequestTooLong,
    InvalidAmount,
    InvalidDelay,
    DeclineReasonRequired,
    InvalidRating,
    CommentTooLong,

    /// <summary>Trop de demandes en attente pour ce séjour.</summary>
    TooManyPendingRequests,

    /// <summary>Limite générale de requêtes par compte dépassée.</summary>
    TooManyRequests,

    /// <summary>Le service Réservation ne répond pas : réessayer plus tard.</summary>
    ReservationServiceUnavailable,
}

/// <summary>
/// Levée par le domaine quand une action est refusée par une règle métier.
/// La couche HTTP la traduit en réponse <c>problem+json</c> avec son code.
/// </summary>
public sealed class RuleException : Exception
{
    public RuleException(RuleCode code, string message) : base(message)
    {
        Code = code;
    }

    public RuleCode Code { get; }
}
