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
/// il faut un jeton valide, chacun ne reçoit que ce qui le concerne, et les
/// applications ne peuvent rien y envoyer.
/// </summary>
public sealed class StayServicesHubTests(StayServicesApiFactory factory) : IClassFixture<StayServicesApiFactory>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Connexion par l'en-tête Authorization (long polling : le serveur de
    /// test ne fait pas de WebSocket, la sécurité est la même).
    /// </summary>
    private HubConnection Connect(string? token, string query = "") =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, AtooAuthentication.RealtimePath + query), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
                if (token is not null)
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(token);
                }
            })
            .AddJsonProtocol(json => json.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper)))
            .Build();

    /// <summary>Le notificateur réel, celui du service.</summary>
    private SignalRRequestNotifier Notifier => new SignalRRequestNotifier(factory.Services.GetRequiredService<IHubContext<StayServicesHub>>());

    private static ServiceRequest RequestFor(Guid guest, Guid hotel) =>
        ServiceRequest.Submit(new StayContext("ATOO-1", hotel, "Awa Traoré", "204", StayPresence.InHouse),
            guest, ServiceCategory.RoomService, "Un café", DateTimeOffset.UtcNow);

    /// <summary>Écoute les événements de demande reçus par une connexion, en JSON brut.</summary>
    private static (List<JsonElement> Received, TaskCompletionSource First) Listen(HubConnection connection)
    {
        var received = new List<JsonElement>();
        var first = new TaskCompletionSource();
        connection.On<JsonElement>(RequestEvents.Updated, e =>
        {
            lock (received)
            {
                received.Add(e);
            }
            first.TrySetResult();
        });
        return (received, first);
    }

    [Fact]
    public async Task Sans_jeton_la_connexion_est_refusee()
    {
        await using var connection = Connect(token: null);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }

    [Fact]
    public async Task Un_jeton_falsifie_est_refuse()
    {
        await using var connection = Connect(TestTokens.Sign(TestTokens.ClientClaims(), secret: new string('x', 48)));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }

    [Fact]
    public async Task Le_jeton_dans_l_URL_est_accepte_pour_le_canal_temps_reel_seulement()
    {
        // Les navigateurs ne peuvent pas poser d'en-tête sur un WebSocket :
        // SignalR passe alors le jeton dans l'URL, uniquement pour ce canal.
        await using var connection = Connect(token: null, query: $"?access_token={TestTokens.Employee()}");
        await connection.StartAsync();
        Assert.Equal(HubConnectionState.Connected, connection.State);

        // Ailleurs, un jeton dans l'URL finirait dans les journaux : refusé.
        using var http = factory.CreateClient();
        var response = await http.GetAsync($"/api/v1/stay-services/session?access_token={TestTokens.Client()}");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Le_voyageur_et_SA_reception_sont_prevenus_personne_d_autre()
    {
        var (guest, hotel) = (Guid.NewGuid(), Guid.NewGuid());
        await using var guestConnection = Connect(TestTokens.Client(guest.ToString()));
        await using var receptionConnection = Connect(TestTokens.Employee(hotel.ToString()));
        await using var otherGuestConnection = Connect(TestTokens.Client(Guid.NewGuid().ToString()));
        await using var otherHotelConnection = Connect(TestTokens.Employee(Guid.NewGuid().ToString()));
        var toGuest = Listen(guestConnection);
        var toReception = Listen(receptionConnection);
        var toOtherGuest = Listen(otherGuestConnection);
        var toOtherHotel = Listen(otherHotelConnection);
        foreach (var connection in new[] { guestConnection, receptionConnection, otherGuestConnection, otherHotelConnection })
        {
            await connection.StartAsync();
        }

        var request = RequestFor(guest, hotel);
        await Notifier.NotifyAsync(request, RequestChange.Created);

        await toGuest.First.Task.WaitAsync(Patience);
        await toReception.First.Task.WaitAsync(Patience);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.Empty(toOtherGuest.Received);
        Assert.Empty(toOtherHotel.Received);

        // Chacun SA vue : le nom du voyageur et le responsable restent à la réception.
        var guestView = Assert.Single(toGuest.Received);
        Assert.Equal("CREATED", guestView.GetProperty("change").GetString());
        Assert.Equal(request.Id, guestView.GetProperty("request").GetProperty("publicId").GetGuid());
        Assert.Equal("PENDING", guestView.GetProperty("request").GetProperty("status").GetString());
        Assert.False(guestView.GetProperty("request").TryGetProperty("guestName", out _));
        Assert.Equal("Awa Traoré", Assert.Single(toReception.Received).GetProperty("request").GetProperty("guestName").GetString());
    }

    [Fact]
    public async Task Confier_une_demande_ne_previent_que_la_reception()
    {
        var (guest, hotel) = (Guid.NewGuid(), Guid.NewGuid());
        await using var guestConnection = Connect(TestTokens.Client(guest.ToString()));
        await using var receptionConnection = Connect(TestTokens.Employee(hotel.ToString()));
        var toGuest = Listen(guestConnection);
        var toReception = Listen(receptionConnection);
        await guestConnection.StartAsync();
        await receptionConnection.StartAsync();

        await Notifier.NotifyAsync(RequestFor(guest, hotel), RequestChange.Assigned);

        await toReception.First.Task.WaitAsync(Patience);
        await Task.Delay(TimeSpan.FromMilliseconds(300));
        Assert.Empty(toGuest.Received);
    }

    [Fact]
    public async Task Sans_la_permission_un_agent_ATOO_ou_un_employe_sans_hotel_est_deconnecte()
    {
        var tokens = new[]
        {
            TestTokens.Backoffice(["stay.requests"]),
            TestTokens.Employee(hotelPublicId: null, isOwner: true),
            TestTokens.Employee(permissions: ["calls.answer"]),
        };
        foreach (var token in tokens)
        {
            await using var connection = Connect(token);
            var closed = new TaskCompletionSource();
            connection.Closed += _ =>
            {
                closed.TrySetResult();
                return Task.CompletedTask;
            };

            await connection.StartAsync();

            await closed.Task.WaitAsync(Patience);
            Assert.Equal(HubConnectionState.Disconnected, connection.State);
        }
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
