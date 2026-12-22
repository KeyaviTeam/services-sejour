using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Atoo.StayServices.Tests.Supervision;

/// <summary>
/// Un faux Prometheus sur un vrai port local. Les réponses se choisissent par
/// un morceau de la requête ; une requête sans réponse prévue rend une liste vide.
/// </summary>
public sealed class FakePrometheus : IAsyncDisposable
{
    private readonly WebApplication _app;

    /// <summary>Une suite : ses étiquettes en JSON, et sa valeur selon le nombre de minutes avant maintenant.</summary>
    public sealed record Answer(string Match, string Labels, Func<double, double?> ValueAt);

    public ConcurrentQueue<Answer> Answers { get; } = new();
    public ConcurrentQueue<string> Received { get; } = new();
    public bool IsBroken { get; set; }
    public string? RawBody { get; set; }
    public string Url { get; }

    private FakePrometheus(WebApplication app, string url)
    {
        _app = app;
        Url = url;
    }

    public static async Task<FakePrometheus> StartAsync(TimeProvider clock)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        FakePrometheus? self = null;
        app.MapPost("/api/v1/{kind}", async (string kind, HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            return self!.Reply(kind, name => form[name].ToString(), clock.GetUtcNow());
        });
        await app.StartAsync();
        self = new FakePrometheus(app, app.Urls.Single());
        return self;
    }

    public void Say(string match, string labels, Func<double, double?> valueAt) => Answers.Enqueue(new Answer(match, labels, valueAt));

    private IResult Reply(string kind, Func<string, string> form, DateTimeOffset now)
    {
        var query = form("query");
        Received.Enqueue(query);
        if (IsBroken)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        if (RawBody is not null)
        {
            return Results.Text(RawBody, "application/json");
        }

        string Point(double at, double value) => string.Create(CultureInfo.InvariantCulture, $"[{at},\"{value}\"]");
        double Before(double at) => (now.ToUnixTimeSeconds() - at) / 60;
        var results = Answers.Where(a => query.Contains(a.Match, StringComparison.Ordinal)).Select(a =>
        {
            if (kind == "query")
            {
                var time = double.Parse(form("time"), CultureInfo.InvariantCulture);
                return $"{{\"metric\":{a.Labels},\"value\":{Point(time, a.ValueAt(0) ?? double.NaN)}}}";
            }
            var (start, end, step) = (Number("start"), Number("end"), Number("step"));
            double Number(string name) => double.Parse(form(name), CultureInfo.InvariantCulture);
            var points = Enumerable.Range(0, (int)((end - start) / step) + 1).Select(i => start + (i * step))
                .Select(at => (At: at, Value: a.ValueAt(Before(at)))).Where(p => p.Value is not null).Select(p => Point(p.At, p.Value!.Value));
            return $"{{\"metric\":{a.Labels},\"values\":[{string.Join(',', points)}]}}";
        });
        return Results.Text($"{{\"status\":\"success\",\"data\":{{\"result\":[{string.Join(',', results)}]}}}}", "application/json");
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
