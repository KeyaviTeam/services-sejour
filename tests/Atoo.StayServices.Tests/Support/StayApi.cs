using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Atoo.StayServices.Api.Application;
using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Messaging;
using Atoo.StayServices.Api.Realtime;
using Atoo.StayServices.Api.Security;
using Atoo.StayServices.Api.Stays;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace Atoo.StayServices.Tests.Support;

/// <summary>
/// Le vrai service, branché sur un vrai PostgreSQL, avec deux doublures
/// seulement : l'envoi temps réel (<see cref="RecordingNotifier"/>) et
/// l'horloge, qu'on avance à la main. Les séjours arrivent par les vrais
/// messages d'Hébergement (<see cref="PublishAsync(string, object, Guid?, int)"/>).
/// </summary>
/// <param name="settings">Réglages en plus (par exemple RabbitMQ activé pour les tests de câblage).</param>
public sealed class StayApi(PostgresFixture database, IReadOnlyDictionary<string, string>? settings = null) : StayServicesApiFactory
{
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);
    public RecordingNotifier Notifier { get; } = new();

    protected override string ConnectionString => database.ConnectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(key, value);
        }
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IRequestNotifier>();
            services.AddSingleton<IRequestNotifier>(Notifier);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }

    /// <summary>Client qui porte un jeton de voyageur (ou un jeton quelconque, pour les refus).</summary>
    public HttpClient ClientFor(string token)
    {
        var http = CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    /// <summary>
    /// Client d'un employé : son jeton, l'hôtel dans l'en-tête, et ses droits
    /// enregistrés dans le service comme s'ils étaient arrivés par message.
    /// </summary>
    public HttpClient ClientFor(TestStaff staff)
    {
        Grant(staff);
        var http = ClientFor(staff.Token);
        if (staff.Hotel is not null)
        {
            http.DefaultRequestHeaders.Add(StaffHeaders.Establishment, staff.Hotel);
        }
        return http;
    }

    /// <summary>Enregistre les droits d'un employé de test sur son hôtel (s'il en désigne un).</summary>
    public void Grant(TestStaff staff)
    {
        if (staff.Hotel is not null)
        {
            GrantAsync(Guid.Parse(staff.Hotel), staff.Subject, staff.Permissions, staff.IsOwner).GetAwaiter().GetResult();
        }
    }

    /// <summary>Révisions toujours croissantes : chaque état enregistré par un test remplace le précédent.</summary>
    private static long _revision = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Enregistre un état de droits, exactement comme le ferait le message staff.access.updated.</summary>
    public async Task<bool> GrantAsync(Guid hotel, Guid subject, string[] permissions, bool isOwner = false, bool revoked = false, long? revision = null)
    {
        using var scope = Services.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<StaffAccessService>();
        return await access.ApplyAsync(
            new StaffAccessUpdate(hotel, subject, isOwner, permissions, revoked, revision ?? Interlocked.Increment(ref _revision)),
            CancellationToken.None);
    }

    /// <summary>Remet un message (enveloppe complète) au vrai traitement, comme s'il arrivait de RabbitMQ.</summary>
    public Task<MessageOutcome> PublishAsync(string type, object data, Guid? messageId = null, int version = 1) =>
        PublishAsync(TestMessages.Envelope(type, data, messageId, version));

    /// <summary>Remet un message brut au vrai traitement.</summary>
    public async Task<MessageOutcome> PublishAsync(string json)
    {
        using var scope = Services.CreateScope();
        var processor = scope.ServiceProvider.GetRequiredService<MessageProcessor>();
        return await processor.ProcessAsync(MessageEnvelope.Parse(System.Text.Encoding.UTF8.GetBytes(json)), CancellationToken.None);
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

    /// <summary>Le champ <c>code</c> du corps d'erreur commun.</summary>
    public static async Task<string?> ProblemCodeAsync(this HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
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
