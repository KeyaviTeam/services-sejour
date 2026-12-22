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

    /// <summary>
    /// Introuvable : volontairement indistinct de « ce n'est pas à vous ».
    /// Répondre « existe mais interdit » apprendrait à un curieux qu'une
    /// demande existe.
    /// </summary>
    RequestNotFound,

    /// <summary>
    /// Le voyageur n'est pas (ou plus) installé à l'hôtel : pas de demande
    /// possible. Aussi la réponse pour un séjour inconnu ou à quelqu'un d'autre.
    /// </summary>
    StayNotInHouse,

    /// <summary>Avis impossible avant l'arrivée (même remarque que <see cref="StayNotInHouse"/>).</summary>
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

    /// <summary>Point coché inconnu, ou trop de points.</summary>
    InvalidTag,

    /// <summary>Trop de demandes en attente pour ce séjour.</summary>
    TooManyPendingRequests,

    /// <summary>Page « Santé d'Atoo » : Prometheus est arrêté, injoignable ou ne reçoit plus rien.</summary>
    MeasuresUnavailable,

    /// <summary>Limite générale de requêtes dépassée (même code que l'ancien backend).</summary>
    ApiRateLimitExceeded,

    // Carte des services.

    /// <summary>Service de la carte mal rempli (nom, rubrique, horaires…).</summary>
    InvalidMenuItem,

    /// <summary>Service inconnu de cette carte (ou d'un autre hôtel).</summary>
    MenuItemNotFound,

    /// <summary>La carte a atteint son nombre maximal de services.</summary>
    MenuFull,

    /// <summary>Commande mal formée (vide, doublon, trop de lignes, rubriques mêlées…).</summary>
    InvalidOrder,

    /// <summary>Un service commandé n'est plus proposé, ou pas à cette heure.</summary>
    ItemUnavailable,

    /// <summary>Les prix ont changé depuis que le voyageur a ouvert la carte : il doit revoir le total.</summary>
    MenuChanged,

    /// <summary>Heure de réservation absente, passée ou trop lointaine.</summary>
    InvalidBookingTime,

    /// <summary>Le prix vient de la carte : la réception ne le change pas en acceptant.</summary>
    PriceFixedByMenu,

    /// <summary>Le voyageur doit d'abord confirmer le prix annoncé par l'hôtel.</summary>
    AwaitingGuestApproval,

    /// <summary>Rien à confirmer : aucun prix n'attend l'accord du voyageur.</summary>
    NothingToApprove,
}

/// <summary>
/// Levée par le domaine quand une action est refusée par une règle métier.
/// La couche HTTP la traduit en réponse au format commun, avec son code.
/// </summary>
public sealed class RuleException : Exception
{
    public RuleException(RuleCode code, string message) : base(message)
    {
        Code = code;
    }

    public RuleCode Code { get; }
}
