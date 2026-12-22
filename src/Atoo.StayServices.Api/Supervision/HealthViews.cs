namespace Atoo.StayServices.Api.Supervision;

// Contrat « Sante v1 » (atoo-contracts, openapi/sante.yaml). Le serveur envoie
// des codes et des nombres ; le back-office écrit les phrases.

/// <summary>État d'un service. <c>Unknown</c> : aucune mesure à ce moment-là, jamais « tout va bien ».</summary>
public enum HealthState
{
    Unknown,
    Ok,
    Slow,
    Errors,
    Down,
}

/// <summary>Causes que les mesures permettent de désigner.</summary>
public enum HealthCause
{
    DatabaseDown,
    DatabaseFull,
    ServiceConnections,
    ServerMemory,
    ServiceMemory,
    ServerCpu,
    Traffic,
    Restart,
}

/// <param name="Value">La mesure qui désigne cette cause (connexions, pour cent, demandes par minute).</param>
/// <param name="Limit">Sa limite, ou sa valeur habituelle pour <see cref="HealthCause.Traffic"/>.</param>
/// <param name="At">Quand, pour <see cref="HealthCause.Restart"/>.</param>
public sealed record CauseView(HealthCause Code, double? Value, double? Limit, DateTimeOffset? At);

/// <param name="Since">Début de l'état actuel s'il est mauvais ; avec <paramref name="SinceEarlier"/>, il a commencé avant.</param>
/// <param name="Response">95 demandes sur 100 sont plus rapides (secondes) ; plafonné à 10.</param>
/// <param name="UsualResponse">Valeur habituelle des dernières 24 heures ; <c>null</c> : pas assez de mesures.</param>
/// <param name="States">Un état par minute, de <see cref="HealthOverview.From"/> à maintenant.</param>
/// <param name="Hours">Le pire état de chacune des 24 dernières heures, la plus ancienne d'abord.</param>
public sealed record ServiceHealthView(
    string Code,
    HealthState State,
    DateTimeOffset? Since,
    bool SinceEarlier,
    double? Response,
    double? UsualResponse,
    double? ErrorPercent,
    double? RequestsPerMinute,
    double? UsualRequestsPerMinute,
    IReadOnlyList<CauseView> Causes,
    IReadOnlyList<HealthState> States,
    IReadOnlyList<double?> Responses,
    IReadOnlyList<HealthState> Hours);

public sealed record AddressView(string Host, bool Up, DateTimeOffset? CertificateExpiresAt);

public sealed record ServerView(double? CpuPercent, double? MemoryPercent, double? DiskPercent);

/// <param name="History">Connexions ouvertes, minute par minute.</param>
public sealed record DatabaseView(bool? Up, int? Connections, int? MaxConnections, IReadOnlyList<double?> History);

public sealed record QueueView(string Name, int Messages, bool Failed);

public sealed record MessagesView(int? Waiting, int? Failed, IReadOnlyList<QueueView> Queues);

/// <summary>Un conteneur (re)démarré dans les dernières 24 heures : mise à jour, réglage ou redémarrage.</summary>
public sealed record RestartView(string Container, DateTimeOffset At);

public sealed record HealthOverview(
    DateTimeOffset MeasuredAt,
    DateTimeOffset From,
    int StepSeconds,
    string? LogsUrl,
    IReadOnlyList<ServiceHealthView> Services,
    IReadOnlyList<AddressView> Addresses,
    ServerView Server,
    DatabaseView Database,
    MessagesView Messages,
    IReadOnlyList<RestartView> Restarts);

public sealed record HealthPoint(DateTimeOffset At, HealthState State, double? Response, double? RequestsPerMinute);

public sealed record ConnectionsView(int? Active, int Limit);

public sealed record ServiceDetailView(
    string Code, string Period, int StepSeconds, IReadOnlyList<HealthPoint> Points, ConnectionsView? Connections, double? MemoryPercent);

public enum WatchKind
{
    Disk,
    ServerMemory,
    ContainerMemory,
    Certificate,
    FailedMessages,
    Backup,
}

/// <param name="Subject">Conteneur ou adresse concernés, sinon <c>null</c>.</param>
/// <param name="Value">Pour cent, ou nombre de messages.</param>
/// <param name="PerDay">Évolution par jour, en points de pourcentage ; <c>null</c> : pas assez de recul.</param>
/// <param name="Date">Quand la limite sera atteinte au rythme actuel, ou expiration du certificat.</param>
/// <param name="ToDo">Quelque chose est à faire.</param>
public sealed record WatchItem(WatchKind Kind, string? Subject, double? Value, double? PerDay, DateTimeOffset? Date, bool ToDo);

/// <param name="Days">Le pire état de chaque jour ; <c>Unknown</c> avant les premières mesures.</param>
/// <param name="AvailablePercent">Part des contrôles réussis ; <c>null</c> : aucun contrôle.</param>
public sealed record ServiceDaysView(string Code, IReadOnlyList<HealthState> Days, double? AvailablePercent);

/// <param name="To"><c>null</c> : toujours en cours.</param>
public sealed record IncidentView(string Code, HealthState State, DateTimeOffset From, DateTimeOffset? To, int Minutes);

public sealed record HealthWatchView(
    DateOnly FirstDay,
    DateTimeOffset? MeasuredSince,
    IReadOnlyList<WatchItem> Items,
    IReadOnlyList<ServiceDaysView> Services,
    IReadOnlyList<IncidentView> Incidents);
