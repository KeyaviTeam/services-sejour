using Atoo.StayServices.Api.Common;
using Microsoft.Extensions.Options;

namespace Atoo.StayServices.Api.Supervision;

/// <summary>
/// Lit les mesures et en fait les trois vues de la page « Santé d'Atoo » :
/// maintenant (avec l'heure et les 24 heures passées), un service, et ce qui
/// est à surveiller sur 15 jours. Ne modifie rien, nulle part.
/// </summary>
public sealed class HealthReader(PrometheusClient prometheus, HealthCache cache, IOptions<SupervisionOptions> options, TimeProvider clock)
{
    // Calculées chaque minute par Prometheus (atoo-infra, mesures/regles.yml) :
    // relire 15 jours ne coûte presque rien au serveur.
    private const string ResponseQuery = "atoo:reponse95:5m";
    private const string RequestsQuery = "atoo:demandes:5m";
    private const string ErrorsQuery = "atoo:erreurs:5m";

    private const string ProbeQuery = "min by (nom) (probe_success{vue=\"interne\"})";
    private const string KeycloakQuery = "max by (nom) (probe_duration_seconds{vue=\"interne\",nom=\"Connexion\"})";
    private const string BusyConnectionsQuery = "sum by (datname) (pg_stat_activity_count{state=~\"active|idle in transaction.*\"})";
    private const string CpuQuery = "100 - 100 * avg(rate(node_cpu_seconds_total{mode=\"idle\"}[5m]))";
    private const string MemoryQuery = "100 - 100 * max(node_memory_MemAvailable_bytes) / max(node_memory_MemTotal_bytes)";
    private const string DiskQuery = "100 - 100 * max(node_filesystem_avail_bytes{mountpoint=\"/\"}) / max(node_filesystem_size_bytes{mountpoint=\"/\"})";
    private const string QueuesQuery = "sum by (queue) (rabbitmq_detailed_queue_messages_ready) > 0";
    private const string QueuesKnownQuery = "count(rabbitmq_detailed_queue_messages_ready)";
    private const string CertificateQuery = "min by (nom) (probe_ssl_earliest_cert_expiry{vue=\"publique\"})";

    /// <summary>L'identifiant d'un conteneur ne dit rien : « conteneur_nom » porte son nom (voir mesures.alloy).</summary>
    private const string Named = " * on (cid) group_left (conteneur) group by (cid, conteneur) (conteneur_nom)";

    private const string ContainerMemoryQuery =
        "max by (conteneur) ((100 * container_memory_working_set_bytes / (container_spec_memory_limit_bytes > 0))" + Named + ")";
    private const string ContainerStartQuery = "max by (conteneur) (container_start_time_seconds" + Named + ")";

    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private const int HistoryDays = 15;

    // ------------------------------------------------------------------ maintenant

    public Task<HealthOverview> OverviewAsync(CancellationToken ct) => cache.GetAsync("overview", TimeSpan.FromSeconds(15), ReadOverviewAsync, ct);

    private async Task<HealthOverview> ReadOverviewAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var hour = new Window(Floor(now, Minute), Minute, 61);

        var day = DayAsync(ct);
        var readings = ReadingsAsync(hour, ProbeQuery, ct);
        var busy = prometheus.RangeAsync(BusyConnectionsQuery, hour, ct);
        var connections = prometheus.RangeAsync("sum(pg_stat_activity_count)", hour, ct);
        var maxConnections = ScalarAsync("max(pg_settings_max_connections)", now, ct);
        var databaseUp = ScalarAsync("min(pg_up)", now, ct);
        var cpu = ScalarAsync(CpuQuery, now, ct);
        var memory = ScalarAsync(MemoryQuery, now, ct);
        var disk = ScalarAsync(DiskQuery, now, ct);
        var queues = prometheus.InstantAsync(QueuesQuery, now, ct);
        var queuesKnown = ScalarAsync(QueuesKnownQuery, now, ct);
        var addresses = prometheus.InstantAsync("min by (nom) (probe_success{vue=\"publique\"})", now, ct);
        var certificates = prometheus.InstantAsync(CertificateQuery, now, ct);
        var containerMemory = prometheus.InstantAsync(ContainerMemoryQuery, now, ct);
        var starts = prometheus.InstantAsync(ContainerStartQuery, now, ct);
        await Task.WhenAll(day, readings, busy, connections, maxConnections, databaseUp, cpu, memory, disk, queues, queuesKnown,
            addresses, certificates, containerMemory, starts);

        var measured = readings.Result;
        if (measured.Values.All(r => r.TakeLast(5).All(x => x.Probe is null)))
        {
            // Prometheus répond mais ne reçoit plus rien : le collecteur est arrêté.
            throw PrometheusClient.Unavailable();
        }

        var server = new ServerView(Round(cpu.Result), Round(memory.Result), Round(disk.Result));
        var history = Only(connections.Result) ?? new double?[hour.Count];
        var database = new DatabaseView(
            databaseUp.Result is { } up ? up > 0 : null, Whole(Latest(history)), Whole(maxConnections.Result), history);
        var restarts = starts.Result
            .Select(s => new RestartView(s.Label("conteneur"), DateTimeOffset.FromUnixTimeSeconds((long)s.Value)))
            .Where(r => r.At > now.AddDays(-1) && r.At <= now)
            .OrderByDescending(r => r.At)
            .ToList();

        var services = HealthCatalog.Services.Select(service =>
        {
            var points = measured[service.Code];
            var context = new CauseContext(
                server, database,
                Busy: service.Database is null ? null : Peak(busy.Result.FirstOrDefault(s => s.Label("datname") == service.Database)?.Values),
                Memory: containerMemory.Result.FirstOrDefault(s => s.Label("conteneur") == service.Code)?.Value,
                RestartedAt: restarts.Where(r => r.Container == service.Code).Select(r => (DateTimeOffset?)r.At).FirstOrDefault());
            return ServiceView(service, hour, points, day.Result[service.Code], context);
        }).ToList();

        var expiries = certificates.Result.ToDictionary(s => s.Label("nom"), s => DateTimeOffset.FromUnixTimeSeconds((long)s.Value));
        return new HealthOverview(
            now, hour.Start, (int)hour.Step.TotalSeconds, LogsUrl(), services,
            [.. addresses.Result.OrderBy(s => s.Label("nom"), StringComparer.Ordinal).Select(s =>
                new AddressView(s.Label("nom"), s.Value > 0, expiries.TryGetValue(s.Label("nom"), out var at) ? at : null))],
            server, database, Messages(queues.Result, queuesKnown.Result is not null), restarts);
    }

    private sealed record CauseContext(ServerView Server, DatabaseView Database, double? Busy, double? Memory, DateTimeOffset? RestartedAt);

    private static ServiceHealthView ServiceView(WatchedService service, Window hour, Reading[] points, Reading[] day, CauseContext context)
    {
        var probedOnly = service.Code == HealthCatalog.Keycloak;
        var states = points.Select(p => HealthRules.StateOf(p, probedOnly)).ToArray();
        var (state, badPoints) = HealthRules.Current(states);
        DateTimeOffset? since = badPoints > 0 ? hour.At(states.Length - badPoints) : null;

        var last = points[^1] is { Probe: null, Requests: null } && points.Length > 1 ? points[^2] : points[^1];
        // Les heures calmes ne comptent pas : « habituel » veut dire « quand on s'en sert ».
        var used = day.Where(p => probedOnly || p.Requests >= 1).ToArray();
        var usualResponse = HealthRules.Usual(used.Select(p => p.Response));
        var usualRequests = HealthRules.Usual(used.Select(p => p.Requests / 5));
        var perMinute = last.Requests / 5;

        return new ServiceHealthView(
            service.Code, state, since, SinceEarlier: badPoints == states.Length,
            Round(last.Response, 3), Round(usualResponse, 3),
            last.Requests > 0 ? Round(100 * (last.Errors ?? 0) / last.Requests, 2) : null,
            Round(perMinute, 1), Round(usualRequests, 1),
            HealthRules.IsBad(state) ? Causes(service, state, since, perMinute, usualRequests, context) : [],
            states, [.. points.Select(p => Round(p.Response, 3))],
            [.. day.Select(p => HealthRules.StateOf(p, probedOnly)).Skip(1).Chunk(12).Select(HealthRules.Worst)]);
    }

    /// <summary>
    /// Causes probables, la plus proche de la panne d'abord. Une liste vide
    /// veut dire que ces mesures ne suffisent pas : le back-office le dit.
    /// </summary>
    private static List<CauseView> Causes(
        WatchedService service, HealthState state, DateTimeOffset? since, double? perMinute, double? usualPerMinute, CauseContext c)
    {
        var causes = new List<CauseView>();
        void Add(HealthCause code, bool found, double? value = null, double? limit = null, DateTimeOffset? at = null)
        {
            if (found)
            {
                causes.Add(new CauseView(code, Round(value), Round(limit), at));
            }
        }

        if (service.Database is not null)
        {
            Add(HealthCause.DatabaseDown, c.Database.Up is false);
            Add(HealthCause.DatabaseFull, 100d * c.Database.Connections / c.Database.MaxConnections > HealthRules.DatabasePercent,
                c.Database.Connections, c.Database.MaxConnections);
            Add(HealthCause.ServiceConnections, 100 * c.Busy / service.ConnectionBudget > HealthRules.ConnectionsPercent, c.Busy, service.ConnectionBudget);
        }
        Add(HealthCause.ServiceMemory, c.Memory > HealthRules.ContainerMemoryPercent, c.Memory, 100);
        Add(HealthCause.ServerMemory, c.Server.MemoryPercent > HealthRules.ServerMemoryPercent, c.Server.MemoryPercent, 100);
        Add(HealthCause.ServerCpu, c.Server.CpuPercent > HealthRules.ServerCpuPercent, c.Server.CpuPercent, 100);
        if (state != HealthState.Down)
        {
            Add(HealthCause.Traffic, perMinute * 5 >= HealthRules.MinRequests && perMinute > HealthRules.TrafficFactor * usualPerMinute, perMinute, usualPerMinute);
        }
        Add(HealthCause.Restart, c.RestartedAt > since - HealthRules.RestartNotice, at: c.RestartedAt);
        return causes;
    }

    private static MessagesView Messages(IReadOnlyList<Sample> queues, bool known)
    {
        var all = queues
            .Select(q => new QueueView(q.Label("queue"), (int)q.Value, q.Label("queue").EndsWith(".dlq", StringComparison.Ordinal)))
            .OrderByDescending(q => q.Failed).ThenByDescending(q => q.Messages).ToList();
        return known
            ? new MessagesView(all.Where(q => !q.Failed).Sum(q => q.Messages), all.Where(q => q.Failed).Sum(q => q.Messages), all)
            : new MessagesView(null, null, []);
    }

    /// <summary>Les 24 dernières heures, par pas de 5 minutes (289 points : le premier ferme l'heure d'avant).</summary>
    private Task<Dictionary<string, Reading[]>> DayAsync(CancellationToken ct) => cache.GetAsync("day", FiveMinutes, token =>
        ReadingsAsync(new Window(Floor(clock.GetUtcNow(), FiveMinutes), FiveMinutes, 289), AverageProbe(FiveMinutes), token), ct);

    // ------------------------------------------------------------------ un service

    /// <summary>Périodes du détail, avec un pas qui garde la courbe lisible.</summary>
    private static readonly Dictionary<string, Window> Periods = new(StringComparer.Ordinal)
    {
        ["1h"] = new Window(default, Minute, 61),
        ["24h"] = new Window(default, FiveMinutes, 289),
        ["7d"] = new Window(default, TimeSpan.FromMinutes(30), 337),
    };

    public Task<ServiceDetailView> ServiceAsync(string code, string? period, CancellationToken ct)
    {
        var service = HealthCatalog.Find(code) ?? throw new RuleException(RuleCode.InvalidRequest, "Service inconnu.");
        if (!Periods.TryGetValue(period ?? "1h", out var window))
        {
            throw new RuleException(RuleCode.InvalidRequest, "Période : 1h, 24h ou 7d.");
        }
        return cache.GetAsync($"service:{service.Code}:{period ?? "1h"}", TimeSpan.FromSeconds(30),
            token => ReadServiceAsync(service, period ?? "1h", window with { End = Floor(clock.GetUtcNow(), window.Step < FiveMinutes ? window.Step : FiveMinutes) }, token), ct);
    }

    private async Task<ServiceDetailView> ReadServiceAsync(WatchedService service, string period, Window window, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var readings = ReadingsAsync(window, period == "1h" ? ProbeQuery : AverageProbe(window.Step), ct, window.Step);
        var busy = prometheus.InstantAsync(BusyConnectionsQuery, now, ct);
        var memory = prometheus.InstantAsync(ContainerMemoryQuery, now, ct);
        await Task.WhenAll(readings, busy, memory);

        var probedOnly = service.Code == HealthCatalog.Keycloak;
        var points = readings.Result[service.Code].Select((r, i) =>
            new HealthPoint(window.At(i), HealthRules.StateOf(r, probedOnly), Round(r.Response, 3), Round(r.Requests / 5, 1))).ToList();
        var connections = service.Database is null
            ? null
            : new ConnectionsView(Whole(busy.Result.FirstOrDefault(s => s.Label("datname") == service.Database)?.Value), service.ConnectionBudget);
        return new ServiceDetailView(service.Code, period, (int)window.Step.TotalSeconds, points, connections,
            Round(memory.Result.FirstOrDefault(s => s.Label("conteneur") == service.Code)?.Value));
    }

    // ------------------------------------------------------------------ à surveiller

    public Task<HealthWatchView> WatchAsync(CancellationToken ct) => cache.GetAsync("watch", TimeSpan.FromMinutes(10), ReadWatchAsync, ct);

    private async Task<HealthWatchView> ReadWatchAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        // Des jours entiers (Abidjan est à l'heure UTC) ; le premier point couvre 00:00 à 00:05.
        var firstDay = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddDays(1 - HistoryDays);
        var end = Floor(now, FiveMinutes);
        var window = new Window(end, FiveMinutes, (int)((end - firstDay) / FiveMinutes));
        var week = new Window(Floor(now, Hour), Hour, (7 * 24) + 1);

        var readings = ReadingsAsync(window, AverageProbe(FiveMinutes), ct);
        var disk = prometheus.RangeAsync(DiskQuery, week, ct);
        var memory = prometheus.RangeAsync(MemoryQuery, week, ct);
        var containers = prometheus.RangeAsync(ContainerMemoryQuery, week, ct);
        var certificates = prometheus.InstantAsync(CertificateQuery, now, ct);
        var failed = prometheus.InstantAsync("sum(rabbitmq_detailed_queue_messages_ready{queue=~\".*[.]dlq\"}) > 0", now, ct);
        await Task.WhenAll(readings, disk, memory, containers, certificates, failed);

        var items = new List<WatchItem>();
        items.AddRange(failed.Result.Select(f => new WatchItem(WatchKind.FailedMessages, null, f.Value, null, null, ToDo: true)));
        items.AddRange(certificates.Result.Select(c =>
        {
            var at = DateTimeOffset.FromUnixTimeSeconds((long)c.Value);
            return new WatchItem(WatchKind.Certificate, c.Label("nom"), null, null, at, ToDo: at < now + HealthRules.CertificateNotice);
        }).OrderBy(c => c.Date).Take(1));
        items.AddRange(containers.Result
            .Select(c => Filling(WatchKind.ContainerMemory, c.Label("conteneur"), c.Values, HealthRules.ContainerMemoryPercent, now))
            .Where(i => i.ToDo || i.Value >= 80).OrderByDescending(i => i.Value).Take(4));
        items.Add(Filling(WatchKind.Disk, null, Only(disk.Result) ?? [], HealthRules.DiskPercent, now));
        items.Add(Filling(WatchKind.ServerMemory, null, Only(memory.Result) ?? [], HealthRules.ServerMemoryPercent, now));
        if (!options.Value.BackupInPlace)
        {
            items.Add(new WatchItem(WatchKind.Backup, null, null, null, null, ToDo: true));
        }

        var services = new List<ServiceDaysView>();
        var incidents = new List<IncidentView>();
        var firstMeasure = window.Count;
        foreach (var service in HealthCatalog.Services)
        {
            var points = readings.Result[service.Code];
            var states = points.Select(p => HealthRules.StateOf(p, service.Code == HealthCatalog.Keycloak)).ToArray();
            var probes = points.Select(p => p.Probe).OfType<double>().ToArray();
            var first = Array.FindIndex(points, p => p.Probe is not null);
            firstMeasure = first < 0 ? firstMeasure : Math.Min(firstMeasure, first);

            var days = states.Chunk(24 * 12).Select(HealthRules.Worst).ToArray();
            services.Add(new ServiceDaysView(service.Code, days, probes.Length == 0 ? null : Math.Round(100 * probes.Average(), 2)));
            incidents.AddRange(HealthRules.Runs(states).Select(run => Incident(service.Code, run, points, window)));
        }

        return new HealthWatchView(
            DateOnly.FromDateTime(firstDay.UtcDateTime),
            firstMeasure < window.Count ? window.At(firstMeasure) : null,
            [.. items.OrderByDescending(i => i.ToDo)], services,
            [.. incidents.OrderByDescending(i => i.From).Take(20)]);
    }

    private static IncidentView Incident(string code, (HealthState State, int First, int Last) run, Reading[] points, Window window)
    {
        var span = points[run.First..(run.Last + 1)];
        // Arrêt : on compte les contrôles échoués, un arrêt d'une minute ne dure pas « 5 min ».
        var minutes = run.State == HealthState.Down
            ? span.Sum(p => 5 * (1 - (p.Probe ?? 1)))
            : span.Length * 5d;
        var ongoing = run.Last >= points.Length - 1;
        return new IncidentView(code, run.State, window.At(run.First) - window.Step, ongoing ? null : window.At(run.Last),
            Math.Max(1, (int)Math.Round(minutes)));
    }

    /// <summary>
    /// Mémoire ou disque qui se remplit. Une baisse brutale (redémarrage,
    /// ménage) remet le compteur à zéro : on ne regarde que ce qui suit.
    /// </summary>
    private static WatchItem Filling(WatchKind kind, string? subject, double?[] hourly, double limit, DateTimeOffset now)
    {
        var from = 0;
        for (var i = 1; i < hourly.Length; i++)
        {
            if (hourly[i] < hourly[i - 1] - 15)
            {
                from = i;
            }
        }
        var value = Latest(hourly);
        var perDay = HealthRules.TrendPerDay(hourly[from..]);
        var full = HealthRules.Reaches(limit, value, perDay, now);
        return new WatchItem(kind, subject, Round(value), Round(perDay, 1), full, ToDo: value >= limit || full < now.AddDays(14));
    }

    // ------------------------------------------------------------------ lecture commune

    /// <summary>Part des contrôles réussis pendant chaque pas : un seul échec d'une minute se voit encore sur 24 heures.</summary>
    private static string AverageProbe(TimeSpan step) => $"min by (nom) (avg_over_time(probe_success{{vue=\"interne\"}}[{(int)step.TotalMinutes}m]))";

    /// <summary>Les quatre mesures de chaque service sur une fenêtre, prêtes pour <see cref="HealthRules.StateOf"/>.</summary>
    /// <param name="peakOver">Pas plus long que 5 minutes : garder le pire de chaque pas.</param>
    private async Task<Dictionary<string, Reading[]>> ReadingsAsync(Window window, string probeQuery, CancellationToken ct, TimeSpan? peakOver = null)
    {
        string Peak(string query) => peakOver > FiveMinutes ? $"max_over_time({query}[{(int)peakOver.Value.TotalMinutes}m])" : query;

        var probe = prometheus.RangeAsync(probeQuery, window, ct);
        var response = prometheus.RangeAsync(Peak(ResponseQuery), window, ct);
        var keycloak = prometheus.RangeAsync(KeycloakQuery, window, ct);
        var requests = prometheus.RangeAsync(Peak(RequestsQuery), window, ct);
        var errors = prometheus.RangeAsync(Peak(ErrorsQuery), window, ct);
        await Task.WhenAll(probe, response, keycloak, requests, errors);

        return HealthCatalog.Services.ToDictionary(s => s.Code, s =>
        {
            double?[]? Of(IReadOnlyList<Series> all) => all.FirstOrDefault(x => x.Label("nom") == s.Label)?.Values;
            var (p, r, d, e) = (Of(probe.Result), Of(s.Code == HealthCatalog.Keycloak ? keycloak.Result : response.Result), Of(requests.Result), Of(errors.Result));
            return Enumerable.Range(0, window.Count).Select(i => new Reading(p?[i], r?[i], d?[i], e?[i])).ToArray();
        });
    }

    private async Task<double?> ScalarAsync(string query, DateTimeOffset at, CancellationToken ct)
    {
        var found = await prometheus.InstantAsync(query, at, ct);
        return found.Count > 0 ? found[0].Value : null;
    }

    /// <summary>La suite d'une requête qui n'en rend qu'une.</summary>
    private static double?[]? Only(IReadOnlyList<Series> found) => found.Count > 0 ? found[0].Values : null;

    private string? LogsUrl() =>
        Uri.TryCreate(options.Value.LogsUrl, UriKind.Absolute, out var url) && url.Scheme == "https" ? url.ToString() : null;

    private static DateTimeOffset Floor(DateTimeOffset at, TimeSpan step) => new(at.UtcTicks - (at.UtcTicks % step.Ticks), TimeSpan.Zero);

    /// <summary>La dernière valeur connue.</summary>
    private static double? Latest(double?[] values) => Array.FindLast(values, v => v is not null);

    /// <summary>Le plus haut des cinq dernières minutes : un instant de calme ne cache pas une saturation.</summary>
    private static double? Peak(double?[]? values) => values?.TakeLast(5).Max();

    private static int? Whole(double? value) => value is { } v ? (int)Math.Round(v) : null;

    private static double? Round(double? value, int digits = 0) => value is { } v ? Math.Round(v, digits) : null;
}
