using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Realtime;
using Atoo.StayServices.Api.Security;
using Atoo.StayServices.Api.Stays;
using Atoo.StayServices.Tests.Support;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Atoo.StayServices.Tests.Realtime;

/// <summary>
/// Le canal temps réel, avec le vrai envoi (<see cref="SignalRRequestNotifier"/>) :
/// il faut un jeton valide, un employé doit avoir les droits sur l'hôtel
/// qu'il désigne, chacun ne reçoit que ce qui le concerne, et les
/// applications ne peuvent rien y envoyer.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class StayServicesHubTests(PostgresFixture database) : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>Vraie base : les droits d'un employé sur l'hôtel désigné y sont lus.</summary>
    private readonly StayApi _api = new(database);

    public void Dispose() => _api.Dispose();

    /// <summary>
    /// Connexion par l'en-tête Authorization (long polling : le serveur de
    /// test ne fait pas de WebSocket, la sécurité est la même).
    /// </summary>
    private HubConnection Connect(string? token, string query = "") =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(_api.Server.BaseAddress, KeycloakAuthentication.RealtimePath + query), options =>
            {
                options.HttpMessageHandlerFactory = _ => _api.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                if (token is not null)
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(token);
                }
            })
            .AddJsonProtocol(json => json.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper)))
            .Build();

    /// <summary>
    /// Connexion d'un employé : ses droits enregistrés, l'hôtel dans l'URL,
    /// comme le fait un navigateur (pas d'en-tête possible sur un WebSocket).
    /// </summary>
    private HubConnection ConnectStaff(TestStaff staff, string? hotelInUrl = null)
    {
        _api.Grant(staff);
        var hotel = hotelInUrl ?? staff.Hotel;
        return Connect(staff.Token, hotel is null ? "" : $"?establishmentId={hotel}");
    }

    /// <summary>Un employé de test, chaque fois une personne différente.</summary>
    private static TestStaff Employee(Guid? hotel, string[]? permissions = null, bool isOwner = false) =>
        TestTokens.Employee(hotel?.ToString(), permissions, isOwner, subject: Guid.NewGuid().ToString());

    /// <summary>Le notificateur réel, celui du service.</summary>
    private SignalRRequestNotifier Notifier => new(_api.Services.GetRequiredService<IHubContext<StayServicesHub>>());

    private static ServiceRequest RequestFor(Guid guest, Guid hotel) =>
        ServiceRequest.Submit(new StayContext("ATOO-1", hotel, "Awa Traoré", "204", StayPresence.InHouse),
            guest, ServiceCategory.RoomService, "Un café", DateTimeOffset.UtcNow);

    /// <summary>Les événements de demande reçus par une connexion, en JSON brut.</summary>
    private sealed class Inbox
    {
        private readonly List<JsonElement> _received = [];

        public Inbox(HubConnection connection) => connection.On<JsonElement>(RequestEvents.Updated, e =>
        {
            lock (_received)
            {
                _received.Add(e);
            }
        });

        public bool IsEmpty
        {
            get { lock (_received) { return _received.Count == 0; } }
        }

        /// <summary>Les événements qui concernent CETTE demande (les sondes de mise en route sont écartées).</summary>
        public List<JsonElement> About(Guid requestId)
        {
            lock (_received)
            {
                return [.. _received.Where(e => e.GetProperty("request").GetProperty("publicId").GetGuid() == requestId)];
            }
        }

        public async Task WaitForAsync(Guid requestId)
        {
            var deadline = DateTime.UtcNow + Patience;
            while (About(requestId).Count == 0)
            {
                Assert.True(DateTime.UtcNow < deadline, "Événement attendu non reçu à temps.");
                await Task.Delay(50);
            }
        }
    }

    /// <summary>
    /// SignalR répond au client AVANT d'avoir fini <c>OnConnectedAsync</c>
    /// (l'entrée dans les groupes) : une notification envoyée juste après
    /// <c>StartAsync</c> peut partir trop tôt. On envoie donc des sondes
    /// jusqu'à ce que chaque connexion attendue en reçoive une : elle est
    /// alors dans ses groupes. Les vraies applications, elles, relisent les
    /// demandes par l'API à l'ouverture.
    /// </summary>
    private async Task WarmUpAsync(Guid guest, Guid hotel, params Inbox[] targets)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (targets.Any(t => t.IsEmpty))
        {
            Assert.True(DateTime.UtcNow < deadline, "Connexion jamais prête.");
            await Notifier.NotifyAsync(RequestFor(guest, hotel), RequestChange.Created);
            await Task.Delay(50);
        }
    }

    private static async Task AssertRefusedAsync(HubConnection connection, HttpStatusCode expected)
    {
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync());
        Assert.Equal(expected, error.StatusCode);
    }

    [Fact]
    public async Task Sans_jeton_la_connexion_est_refusee()
    {
        await using var connection = Connect(token: null);

        await AssertRefusedAsync(connection, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Un_jeton_falsifie_est_refuse()
    {
        await using var connection = Connect(TestTokens.Sign(TestTokens.GuestClaims(), TestTokens.UnknownKey));

        await AssertRefusedAsync(connection, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Le_jeton_dans_l_URL_est_accepte_pour_le_canal_temps_reel_seulement()
    {
        // Les navigateurs ne peuvent pas poser d'en-tête sur un WebSocket :
        // SignalR passe alors le jeton dans l'URL, uniquement pour ce canal.
        await using var connection = Connect(token: null, query: $"?access_token={TestTokens.Client()}");
        await connection.StartAsync();
        Assert.Equal(HubConnectionState.Connected, connection.State);

        // Ailleurs, un jeton dans l'URL finirait dans les journaux : refusé.
        using var http = _api.CreateClient();
        var response = await http.GetAsync($"/api/v1/stay-services/session?access_token={TestTokens.Client()}");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Le_voyageur_et_SA_reception_sont_prevenus_personne_d_autre()
    {
        var (guest, hotel) = (Guid.NewGuid(), Guid.NewGuid());
        await using var guestConnection = Connect(TestTokens.Client(guest.ToString()));
        await using var receptionConnection = ConnectStaff(Employee(hotel));
        await using var otherGuestConnection = Connect(TestTokens.Client(Guid.NewGuid().ToString()));
        await using var otherHotelConnection = ConnectStaff(Employee(Guid.NewGuid()));
        var toGuest = new Inbox(guestConnection);
        var toReception = new Inbox(receptionConnection);
        var toOtherGuest = new Inbox(otherGuestConnection);
        var toOtherHotel = new Inbox(otherHotelConnection);
        foreach (var connection in new[] { guestConnection, receptionConnection, otherGuestConnection, otherHotelConnection })
        {
            await connection.StartAsync();
        }
        await WarmUpAsync(guest, hotel, toGuest, toReception);

        var request = RequestFor(guest, hotel);
        await Notifier.NotifyAsync(request, RequestChange.Created);

        await toGuest.WaitForAsync(request.Id);
        await toReception.WaitForAsync(request.Id);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        // Ni les sondes ni la vraie demande ne sont allées ailleurs.
        Assert.True(toOtherGuest.IsEmpty);
        Assert.True(toOtherHotel.IsEmpty);

        // Chacun SA vue : le nom du voyageur et le responsable restent à la réception.
        var guestView = Assert.Single(toGuest.About(request.Id));
        Assert.Equal("CREATED", guestView.GetProperty("change").GetString());
        Assert.Equal("PENDING", guestView.GetProperty("request").GetProperty("status").GetString());
        Assert.False(guestView.GetProperty("request").TryGetProperty("guestName", out _));
        Assert.Equal("Awa Traoré", Assert.Single(toReception.About(request.Id)).GetProperty("request").GetProperty("guestName").GetString());
    }

    [Fact]
    public async Task Confier_une_demande_ne_previent_que_la_reception()
    {
        var (guest, hotel) = (Guid.NewGuid(), Guid.NewGuid());
        await using var guestConnection = Connect(TestTokens.Client(guest.ToString()));
        await using var receptionConnection = ConnectStaff(Employee(hotel));
        var toGuest = new Inbox(guestConnection);
        var toReception = new Inbox(receptionConnection);
        await guestConnection.StartAsync();
        await receptionConnection.StartAsync();
        await WarmUpAsync(guest, hotel, toGuest, toReception);

        var request = RequestFor(guest, hotel);
        await Notifier.NotifyAsync(request, RequestChange.Assigned);

        await toReception.WaitForAsync(request.Id);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.Empty(toGuest.About(request.Id));
    }

    [Fact]
    public async Task Un_agent_ATOO_ou_un_compte_de_service_n_ouvre_pas_le_canal()
    {
        await using (var agent = Connect(TestTokens.AtooAgent()))
        {
            await AssertRefusedAsync(agent, HttpStatusCode.Forbidden);
        }
        await using var service = Connect(TestTokens.Service("sejour-service"));
        await AssertRefusedAsync(service, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Un_employe_sans_hotel_designe_n_ouvre_pas_le_canal()
    {
        await using var connection = ConnectStaff(Employee(hotel: null, isOwner: true));

        await AssertRefusedAsync(connection, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Un_employe_sans_la_permission_stay_requests_n_ouvre_pas_le_canal()
    {
        await using var connection = ConnectStaff(Employee(Guid.NewGuid(), permissions: ["calls.answer"]));

        await AssertRefusedAsync(connection, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Un_proprietaire_qui_designe_l_hotel_d_un_autre_n_ouvre_pas_le_canal()
    {
        // Propriétaire de son hôtel : ses droits sont enregistrés pour CET hôtel,
        // mais il met celui d'un concurrent dans l'URL.
        await using var connection = ConnectStaff(Employee(Guid.NewGuid(), isOwner: true), hotelInUrl: Guid.NewGuid().ToString());

        await AssertRefusedAsync(connection, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Les_applications_ne_peuvent_rien_invoquer_sur_le_canal()
    {
        await using var connection = Connect(TestTokens.Client());
        await connection.StartAsync();

        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("OnConnectedAsync"));
        await Assert.ThrowsAsync<HubException>(() => connection.InvokeAsync("SendAsync", RequestEvents.Updated, "x"));
    }
}
