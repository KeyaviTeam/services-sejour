namespace Atoo.StayServices.Api.Supervision;

/// <summary>
/// Section de configuration <c>Supervision</c> : où lire les mesures de la
/// plateforme (atoo-infra, docs/sante.md).
/// </summary>
/// <remarks>
/// Facultative : sans adresse (poste de développement, profil « mesures »
/// arrêté), la page « Santé d'Atoo » répond « mesures indisponibles » et le
/// reste du service fonctionne normalement.
/// </remarks>
public sealed class SupervisionOptions
{
    public const string SectionName = "Supervision";

    /// <summary>Adresse interne de Prometheus (réseau Docker), par exemple <c>http://prometheus:9090</c>.</summary>
    public string PrometheusUrl { get; set; } = string.Empty;

    /// <summary>Adresse de Grafana pour l'équipe (lien « Ouvrir les journaux ») ; vide : pas de lien.</summary>
    public string LogsUrl { get; set; } = string.Empty;

    /// <summary>Une sauvegarde hors du serveur est-elle en place ? À passer à vrai le jour où elle existe.</summary>
    public bool BackupInPlace { get; set; }
}
