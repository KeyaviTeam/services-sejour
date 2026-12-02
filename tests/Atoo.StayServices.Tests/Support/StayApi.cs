using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Realtime;
using Atoo.StayServices.Api.Stays;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Atoo.StayServices.Tests.Support;

/// <summary>
/// Le vrai service, branché sur un vrai PostgreSQL, avec trois doublures
/// seulement : le service Réservation (<see cref="FakeStays"/>), l'envoi
/// temps réel (<see cref="RecordingNotifier"/>) et l'horloge, qu'on avance
/// à la main.
/// </summary>
public sealed class StayApi(PostgresFixture database) : StayServicesApiFactory
{
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);
    public FakeStays Stays { get; } = new();
    public RecordingNotifier Notifier { get; } = new();

    protected override string ConnectionString => database.ConnectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IStayDirectory>();
            services.AddSingleton<IStayDirectory>(Stays);
            services.RemoveAll<IRequestNotifier>();
            services.AddSingleton<IRequestNotifier>(Notifier);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }

    public HttpClient ClientFor(string token)
    {
        var http = CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }
}

/// <summary>Lecture des réponses, avec les énumérations écrites comme le contrat l'exige (ROOM_SERVICE).</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper) },
    };

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(Options))!;

    /// <summary>Le champ <c>code</c> d'une réponse <c>problem+json</c>.</summary>
    public static async Task<string?> ProblemCodeAsync(this HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}

/// <summary>
/// Doublure du service Réservation, qui se comporte comme lui : une
/// réservation n'est rendue qu'au voyageur à qui elle appartient (lu dans
/// le jeton transmis).
/// </summary>
public sealed class FakeStays : IStayDirectory
{
    private readonly ConcurrentDictionary<string, (Guid Owner, StayContext Stay)> _stays = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Nombre d'appels reçus : on vérifie qu'on ne le dérange pas pour rien.</summary>
    public int Calls => _calls;

    private int _calls;

    public bool IsDown { get; set; }

    public void Add(Guid owner, StayContext stay) => _stays[stay.Reference] = (owner, stay);

    /// <summary>La réception enregistre une arrivée ou un départ.</summary>
    public void SetPresence(string reference, StayPresence presence)
    {
        var (owner, stay) = _stays[reference];
        _stays[reference] = (owner, stay with { Presence = presence });
    }

    public Task<StayContext?> FindForGuestAsync(string reference, string guestAccessToken, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        if (IsDown)
        {
            throw new RuleException(RuleCode.ReservationServiceUnavailable, "Service Réservation coupé (test).");
        }

        var caller = Guid.Parse(new JsonWebToken(guestAccessToken).Subject);
        return Task.FromResult(_stays.TryGetValue(reference, out var found) && found.Owner == caller ? found.Stay : null);
    }
}

/// <summary>Garde les notifications au lieu de les envoyer, pour vérifier ce qui a été annoncé.</summary>
public sealed class RecordingNotifier : IRequestNotifier
{
    public sealed record Sent(Guid RequestId, RequestChange Change, ServiceStatus Status, Guid GuestId, Guid HotelId);

    public ConcurrentQueue<Sent> All { get; } = new();

    /// <summary>Simule une panne du temps réel (le changement doit quand même être enregistré).</summary>
    public bool IsBroken { get; set; }

    public IEnumerable<Sent> For(Guid requestId) => All.Where(s => s.RequestId == requestId);

    public Task NotifyAsync(ServiceRequest request, RequestChange change)
    {
        if (IsBroken)
        {
            throw new InvalidOperationException("Temps réel coupé (test).");
        }
        All.Enqueue(new Sent(request.Id, change, request.Status, request.GuestId, request.EstablishmentId));
        return Task.CompletedTask;
    }
}
