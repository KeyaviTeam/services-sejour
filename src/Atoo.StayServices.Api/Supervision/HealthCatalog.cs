namespace Atoo.StayServices.Api.Supervision;

/// <summary>Un service suivi.</summary>
/// <param name="Code">Code du contrat, lu par le back-office (et nom du conteneur).</param>
/// <param name="Label">Étiquette <c>nom</c> des mesures (atoo-infra, <c>mesures.alloy</c>) : à changer des deux côtés.</param>
/// <param name="Database">Sa base sur le serveur PostgreSQL commun ; <c>null</c> : base à part, non mesurée.</param>
/// <param name="ConnectionBudget">Connexions qu'il peut ouvrir (atoo-infra, <c>compose.yaml</c>).</param>
public sealed record WatchedService(string Code, string Label, string? Database, int ConnectionBudget);

/// <summary>Les neuf services de la page « Santé d'Atoo », dans l'ordre du contrat.</summary>
public static class HealthCatalog
{
    /// <summary>
    /// Keycloak ne passe pas par la passerelle : on n'a pour lui que la durée
    /// de son contrôle de santé, pas celle des vraies connexions.
    /// </summary>
    public const string Keycloak = "keycloak";

    public static readonly IReadOnlyList<WatchedService> Services =
    [
        new("hebergement", "Réservations et hôtels", "hebergement", 20),
        new("identity", "Comptes et équipes", "identity", 10),
        new(Keycloak, "Connexion", "keycloak", 20),
        new("facturation", "Factures", "billing", 20),
        new("sejour", "Services du séjour", "sejour", 20),
        new("communication", "Messages et appels", "communication", 20),
        new("paiement", "Paiements", "paiement", 10),
        new("notification", "Notifications", "notification", 10),
        new("cms", "Contenu de l’accueil", null, 0),
    ];

    public static WatchedService? Find(string code) => Services.FirstOrDefault(s => s.Code == code);
}
