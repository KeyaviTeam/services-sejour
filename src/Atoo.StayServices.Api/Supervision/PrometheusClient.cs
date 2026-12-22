using System.Globalization;
using System.Text.Json;
using Atoo.StayServices.Api.Common;
using Microsoft.Extensions.Options;

namespace Atoo.StayServices.Api.Supervision;

/// <summary>Une valeur et ses étiquettes.</summary>
public sealed record Sample(IReadOnlyDictionary<string, string> Labels, double Value)
{
    public string Label(string name) => Labels.GetValueOrDefault(name, string.Empty);
}

/// <summary>Une suite de valeurs, une case par pas ; <c>null</c> : pas de mesure à ce moment.</summary>
public sealed record Series(IReadOnlyDictionary<string, string> Labels, double?[] Values)
{
    public string Label(string name) => Labels.GetValueOrDefault(name, string.Empty);
}

/// <summary>Fenêtre de lecture : <paramref name="Count"/> points séparés de <paramref name="Step"/>, le dernier à <paramref name="End"/>.</summary>
public sealed record Window(DateTimeOffset End, TimeSpan Step, int Count)
{
    public DateTimeOffset Start => At(0);

    public DateTimeOffset At(int index) => End - (Step * (Count - 1 - index));
}

/// <summary>
/// Lecture seule de Prometheus, sur le réseau interne.
/// </summary>
/// <remarks>
/// Les requêtes viennent toutes du code (<see cref="HealthReader"/>) : rien de
/// ce qu'envoie le navigateur n'y entre. Prometheus arrêté, lent ou illisible :
/// <see cref="RuleCode.MeasuresUnavailable"/> (503), jamais une page « tout va bien ».
/// </remarks>
public sealed partial class PrometheusClient(IHttpClientFactory httpClients, IOptions<SupervisionOptions> options, ILogger<PrometheusClient> logger)
    : IDisposable
{
    public const string HttpClientName = "prometheus";

    /// <summary>Prometheus partage un petit serveur : quatre lectures à la fois au plus.</summary>
    private readonly SemaphoreSlim _slots = new(4, 4);

    public void Dispose() => _slots.Dispose();

    public async Task<IReadOnlyList<Sample>> InstantAsync(string query, DateTimeOffset at, CancellationToken ct)
    {
        using var body = await GetAsync("query", new() { ["query"] = query, ["time"] = Seconds(at) }, ct);
        return Read(body, result =>
        {
            var value = Number(result.GetProperty("value")[1]);
            return value is { } known ? new Sample(Labels(result), known) : null;
        });
    }

    public async Task<IReadOnlyList<Series>> RangeAsync(string query, Window window, CancellationToken ct)
    {
        using var body = await GetAsync("query_range", new()
        {
            ["query"] = query,
            ["start"] = Seconds(window.Start),
            ["end"] = Seconds(window.End),
            ["step"] = ((long)window.Step.TotalSeconds).ToString(CultureInfo.InvariantCulture),
        }, ct);
        var start = window.Start.ToUnixTimeMilliseconds() / 1000d;
        return Read(body, result =>
        {
            var values = new double?[window.Count];
            foreach (var point in result.GetProperty("values").EnumerateArray())
            {
                var index = (int)Math.Round((point[0].GetDouble() - start) / window.Step.TotalSeconds);
                if (index >= 0 && index < values.Length)
                {
                    values[index] = Number(point[1]);
                }
            }
            return new Series(Labels(result), values);
        });
    }

    private async Task<JsonDocument> GetAsync(string path, Dictionary<string, string> parameters, CancellationToken ct)
    {
        if (!Uri.TryCreate(options.Value.PrometheusUrl.TrimEnd('/') + "/api/v1/" + path, UriKind.Absolute, out var url)
            || url.Scheme is not ("http" or "https"))
        {
            throw Unavailable();
        }

        await _slots.WaitAsync(ct);
        try
        {
            using var form = new FormUrlEncodedContent(parameters);
            using var response = await httpClients.CreateClient(HttpClientName).PostAsync(url, form, ct);
            if (!response.IsSuccessStatusCode)
            {
                LogRefused(logger, (int)response.StatusCode, parameters["query"]);
                throw Unavailable();
            }
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        }
        catch (Exception failure) when (failure is HttpRequestException or JsonException or IOException
            || (failure is OperationCanceledException && !ct.IsCancellationRequested))
        {
            LogUnreachable(logger, failure.GetType().Name);
            throw Unavailable();
        }
        finally
        {
            _slots.Release();
        }
    }

    private static List<T> Read<T>(JsonDocument body, Func<JsonElement, T?> read) where T : class
    {
        try
        {
            return [.. body.RootElement.GetProperty("data").GetProperty("result").EnumerateArray().Select(read).OfType<T>()];
        }
        catch (Exception failure) when (failure is KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException)
        {
            throw Unavailable();
        }
    }

    private static Dictionary<string, string> Labels(JsonElement result) =>
        result.GetProperty("metric").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? string.Empty);

    /// <summary>« NaN » et « +Inf » (par exemple une durée sans aucune demande) ne sont pas des mesures.</summary>
    private static double? Number(JsonElement text) =>
        double.TryParse(text.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    private static string Seconds(DateTimeOffset at) =>
        (at.ToUnixTimeMilliseconds() / 1000d).ToString("0.###", CultureInfo.InvariantCulture);

    public static RuleException Unavailable() => new(RuleCode.MeasuresUnavailable, "Les mesures sont indisponibles pour le moment.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Prometheus a répondu {Status} à : {Query}")]
    private static partial void LogRefused(ILogger logger, int status, string query);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Prometheus injoignable ({Failure})")]
    private static partial void LogUnreachable(ILogger logger, string failure);
}
