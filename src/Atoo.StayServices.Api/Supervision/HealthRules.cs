namespace Atoo.StayServices.Api.Supervision;

/// <summary>Ce qui a été mesuré pour un service à un moment ; <c>null</c> : pas de mesure.</summary>
/// <param name="Probe">Part des contrôles de santé réussis (1 : tous).</param>
/// <param name="Requests">Demandes sur 5 minutes.</param>
/// <param name="Errors">Réponses 5xx sur 5 minutes.</param>
public readonly record struct Reading(double? Probe, double? Response, double? Requests, double? Errors);

/// <summary>
/// Les règles de la page « Santé d'Atoo », sans appel extérieur. Mêmes seuils
/// que les alertes (atoo-infra, <c>alerting/regles.yaml</c>) : la page et le
/// téléphone disent la même chose.
/// </summary>
public static class HealthRules
{
    public const double SlowSeconds = 1;

    /// <summary>En dessous, une seule demande lente suffirait à déclarer le service lent.</summary>
    public const double MinRequests = 20;

    public const double ErrorPercent = 5;
    public const double MinErrors = 5;
    public const double DatabasePercent = 80;
    public const double ConnectionsPercent = 90;
    public const double ServerMemoryPercent = 90;
    public const double ServerCpuPercent = 90;
    public const double ContainerMemoryPercent = 92;
    public const double DiskPercent = 85;
    public const double TrafficFactor = 3;
    public static readonly TimeSpan CertificateNotice = TimeSpan.FromDays(14);

    /// <summary>Un redémarrage est rapproché d'un incident s'il l'a précédé de moins d'une demi-heure.</summary>
    public static readonly TimeSpan RestartNotice = TimeSpan.FromMinutes(30);

    /// <param name="probedOnly">Keycloak : la durée est celle du contrôle, sans nombre de demandes.</param>
    public static HealthState StateOf(Reading r, bool probedOnly = false)
    {
        if (r.Probe is < 1)
        {
            return HealthState.Down;
        }
        if (r.Errors >= MinErrors && r.Requests > 0 && 100 * r.Errors / r.Requests > ErrorPercent)
        {
            return HealthState.Errors;
        }
        if (r.Response > SlowSeconds && (probedOnly || r.Requests >= MinRequests))
        {
            return HealthState.Slow;
        }
        return r.Probe is null ? HealthState.Unknown : HealthState.Ok;
    }

    public static bool IsBad(HealthState state) => state is HealthState.Slow or HealthState.Errors or HealthState.Down;

    /// <summary>
    /// L'état actuel, et depuis combien de points il est mauvais (0 : il va
    /// bien). Un point isolé sans mesure ne coupe pas un incident.
    /// </summary>
    public static (HealthState State, int BadPoints) Current(IReadOnlyList<HealthState> states)
    {
        // Le tout dernier contrôle peut ne pas être encore arrivé.
        var last = states.Count - 1;
        if (last > 0 && states[last] == HealthState.Unknown)
        {
            last--;
        }
        if (last < 0 || !IsBad(states[last]))
        {
            return (last < 0 ? HealthState.Unknown : states[last], 0);
        }
        var first = last;
        for (var i = last - 1; i >= 0 && (IsBad(states[i]) || states[i] == HealthState.Unknown); i--)
        {
            if (IsBad(states[i]))
            {
                first = i;
            }
            else if (i > 0 && !IsBad(states[i - 1]))
            {
                break;
            }
        }
        return (states[last], states.Count - first);
    }

    /// <summary>Le pire état d'un groupe ; <c>Unknown</c> seulement si rien n'a été mesuré.</summary>
    public static HealthState Worst(IEnumerable<HealthState> states) => states.DefaultIfEmpty(HealthState.Unknown).Max();

    /// <summary>Valeur habituelle : la médiane, qu'un incident dans la période ne déplace pas. <c>null</c> sous une heure de mesures.</summary>
    public static double? Usual(IEnumerable<double?> values)
    {
        var known = values.OfType<double>().Order().ToArray();
        return known.Length < 12 ? null : known[known.Length / 2];
    }

    /// <summary>Incidents d'une suite d'états : les mauvais points qui se suivent, avec au plus un point sain entre deux.</summary>
    public static IEnumerable<(HealthState State, int First, int Last)> Runs(IReadOnlyList<HealthState> states)
    {
        var first = -1;
        var last = -1;
        for (var i = 0; i < states.Count; i++)
        {
            if (!IsBad(states[i]))
            {
                continue;
            }
            if (first >= 0 && i - last > 2)
            {
                yield return (Worst(states.Skip(first).Take(last - first + 1)), first, last);
                first = -1;
            }
            first = first < 0 ? i : first;
            last = i;
        }
        if (first >= 0)
        {
            yield return (Worst(states.Skip(first).Take(last - first + 1)), first, last);
        }
    }

    /// <summary>
    /// Évolution par jour (droite des moindres carrés sur des points horaires).
    /// <c>null</c> sous trois jours de recul, ou quand les points ne suivent
    /// pas une droite : mieux vaut ne rien annoncer qu'une date au hasard.
    /// </summary>
    public static double? TrendPerDay(IReadOnlyList<double?> hourly)
    {
        var points = hourly.Select((v, i) => (X: i / 24d, Y: v)).Where(p => p.Y is not null).Select(p => (p.X, Y: p.Y!.Value)).ToArray();
        if (points.Length < 48 || points[^1].X - points[0].X < 3)
        {
            return null;
        }
        var meanX = points.Average(p => p.X);
        var meanY = points.Average(p => p.Y);
        var covariance = points.Sum(p => (p.X - meanX) * (p.Y - meanY));
        var spreadX = points.Sum(p => (p.X - meanX) * (p.X - meanX));
        var spreadY = points.Sum(p => (p.Y - meanY) * (p.Y - meanY));
        if (spreadY == 0)
        {
            return 0;
        }
        var fit = covariance * covariance / (spreadX * spreadY);
        return fit < 0.5 ? null : covariance / spreadX;
    }

    /// <summary>Quand <paramref name="limit"/> sera atteinte à ce rythme ; <c>null</c> : pas dans l'année.</summary>
    public static DateTimeOffset? Reaches(double limit, double? value, double? perDay, DateTimeOffset now)
    {
        if (value is not { } current || perDay is not > 0 || current >= limit)
        {
            return null;
        }
        var days = (limit - current) / perDay.Value;
        return days > 365 ? null : now.AddDays(days);
    }
}
