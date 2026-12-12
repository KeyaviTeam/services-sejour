using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Endpoints;
using Atoo.StayServices.Api.Stays;
using Atoo.StayServices.Tests.Support;

namespace Atoo.StayServices.Tests.Endpoints;

/// <summary>
/// Routes internes du réceptionniste virtuel (service Communication) : lire
/// la carte d'un hôtel, créer une demande au nom du voyageur qui a appelé.
/// Chaque test de sécurité tente un accès qui DOIT être refusé.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class ReceptionistRoutesTests : IDisposable
{
    private const string Internal = StayServiceEndpoints.InternalPrefix;
    private const string Prefix = StayServiceEndpoints.Prefix;
    private const string Communication = "communication-service";

    private readonly PostgresFixture _database;
    private readonly StayApi _api;

    public ReceptionistRoutesTests(PostgresFixture database)
    {
        _database = database;
        _api = new StayApi(database, new Dictionary<string, string> { ["Atoo:Keycloak:ServiceApplications:0"] = Communication });
    }

    public void Dispose() => _api.Dispose();

    private HttpClient CommunicationService() => _api.ClientFor(TestTokens.Service(Communication));

    private static object Request(StayScenario stay, Guid? sourceId = null, string category = "HOUSEKEEPING", string message = "Deux serviettes en plus") =>
        new { sourceId = sourceId ?? Guid.NewGuid(), guestId = stay.GuestId, category, message };

    private static Task<HttpResponseMessage> SubmitAsync(HttpClient by, StayScenario stay, object body) =>
        by.PostAsJsonAsync($"{Internal}/stays/{stay.Reference}/requests", body);

    // -------------------------------------------------------------- Carte

    [Fact]
    public async Task La_carte_ne_montre_que_ce_que_le_voyageur_verrait()
    {
        var stay = new StayScenario(_api);
        using var manager = _api.ClientFor(TestTokens.Employee(stay.HotelId.ToString(), ["tarifs.view", "tarifs.update"], subject: Guid.NewGuid().ToString()));
        var menu = await (await manager.GetAsync($"{Prefix}/hotel/menu")).ReadAsync<List<HotelMenuItemView>>();
        var breakfast = menu.Single(i => i.Name == "Petit-déjeuner continental");
        var priced = await manager.PutAsJsonAsync($"{Prefix}/hotel/menu/items/{breakfast.Id}", new
        {
            section = breakfast.Section,
            category = JsonNamingPolicy.SnakeCaseUpper.ConvertName(breakfast.Category.ToString()),
            name = breakfast.Name,
            description = breakfast.Description,
            priceKind = "FIXED",
            price = 5000,
            delayMinutes = breakfast.DelayMinutes,
            onBooking = breakfast.OnBooking,
            availableFrom = breakfast.AvailableFrom,
            availableTo = breakfast.AvailableTo,
            maxQuantity = breakfast.MaxQuantity,
            team = breakfast.Team,
            offered = true,
        });
        Assert.Equal(HttpStatusCode.OK, priced.StatusCode);
        using var communication = CommunicationService();

        var lines = await (await communication.GetAsync($"{Internal}/establishments/{stay.HotelId}/menu")).ReadAsync<List<InternalMenuLineView>>();

        var line = Assert.Single(lines, l => l.Name == "Petit-déjeuner continental");
        Assert.Equal(5000, line.Price);
        Assert.Equal("FIXED", line.PriceKind);
        // Un service sans prix fixé reste caché, comme pour le voyageur.
        Assert.True(lines.All(l => l.PriceKind != "FIXED" || l.Price is not null));
    }

    [Fact]
    public async Task La_carte_d_un_hotel_qui_ne_l_a_jamais_ouverte_est_vide_et_rien_n_est_cree()
    {
        using var communication = CommunicationService();
        var hotel = Guid.NewGuid();

        var lines = await (await communication.GetAsync($"{Internal}/establishments/{hotel}/menu")).ReadAsync<List<InternalMenuLineView>>();

        Assert.Empty(lines);
    }

    // ------------------------------------------------------------ Demande

    [Fact]
    public async Task La_demande_arrive_a_la_reception_au_nom_du_voyageur()
    {
        var stay = new StayScenario(_api);
        using var communication = CommunicationService();

        var response = await SubmitAsync(communication, stay, Request(stay));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var inHotel = Assert.Single(await stay.HotelListAsync());
        Assert.Equal(ServiceCategory.Housekeeping, inHotel.Category);
        Assert.Equal("Deux serviettes en plus", inHotel.Message);
        Assert.Equal("Awa Traoré", inHotel.GuestName);
        // Le voyageur la voit aussi dans son appli.
        var mine = await (await stay.Guest.GetAsync($"{stay.GuestRoute()}/requests")).ReadAsync<List<GuestRequestView>>();
        Assert.Single(mine);
    }

    [Fact]
    public async Task La_meme_demande_renvoyee_n_est_creee_qu_une_fois()
    {
        var stay = new StayScenario(_api);
        using var communication = CommunicationService();
        var sourceId = Guid.NewGuid();

        var first = await SubmitAsync(communication, stay, Request(stay, sourceId));
        var again = await SubmitAsync(communication, stay, Request(stay, sourceId));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Single(await stay.HotelListAsync());
    }

    [Fact]
    public async Task Un_identifiant_deja_pris_par_un_autre_sejour_n_apprend_rien()
    {
        var stay = new StayScenario(_api);
        var other = new StayScenario(_api);
        using var communication = CommunicationService();
        var sourceId = Guid.NewGuid();
        await SubmitAsync(communication, stay, Request(stay, sourceId));

        var response = await SubmitAsync(communication, other, Request(other, sourceId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_REQUEST", await response.ProblemCodeAsync());
        Assert.Empty(await other.HotelListAsync());
    }

    [Fact]
    public async Task Le_sejour_d_un_autre_voyageur_est_refuse_comme_pas_arrive()
    {
        var stay = new StayScenario(_api);
        using var communication = CommunicationService();

        var response = await SubmitAsync(communication, stay,
            new { sourceId = Guid.NewGuid(), guestId = Guid.NewGuid(), category = "HOUSEKEEPING", message = "x" });

        Assert.Equal("STAY_NOT_IN_HOUSE", await response.ProblemCodeAsync());
        Assert.Empty(await stay.HotelListAsync());
    }

    [Fact]
    public async Task Avant_l_arrivee_la_demande_est_refusee()
    {
        var stay = new StayScenario(_api, StayPresence.NotArrived);
        using var communication = CommunicationService();

        var response = await SubmitAsync(communication, stay, Request(stay));

        Assert.Equal("STAY_NOT_IN_HOUSE", await response.ProblemCodeAsync());
    }

    [Theory]
    [InlineData("HACK", "Deux serviettes", "INVALID_CATEGORY")]
    [InlineData("HOUSEKEEPING", "   ", "REQUEST_EMPTY")]
    public async Task Une_demande_mal_formee_est_refusee_avec_un_code_lisible(string category, string message, string code)
    {
        var stay = new StayScenario(_api);
        using var communication = CommunicationService();

        var response = await SubmitAsync(communication, stay, Request(stay, category: category, message: message));

        Assert.Equal(code, await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Sans_identifiant_ni_voyageur_la_demande_est_refusee()
    {
        var stay = new StayScenario(_api);
        using var communication = CommunicationService();

        var noSource = await SubmitAsync(communication, stay, new { guestId = stay.GuestId, category = "HOUSEKEEPING", message = "x" });
        var noGuest = await SubmitAsync(communication, stay, new { sourceId = Guid.NewGuid(), category = "HOUSEKEEPING", message = "x" });

        Assert.Equal("INVALID_REQUEST", await noSource.ProblemCodeAsync());
        Assert.Equal("INVALID_REQUEST", await noGuest.ProblemCodeAsync());
    }

    // ------------------------------------------------------------ Sécurité

    public static TheoryData<string> Outsiders => new()
    {
        TestTokens.Client(),
        TestTokens.Employee(Guid.NewGuid().ToString(), ["stay.requests", "tarifs.view"]).Token,
        TestTokens.AtooAgent(),
        // Compte de service non listé (Services du séjour lui-même, Facturation…).
        TestTokens.Service("sejour-service"),
    };

    [Theory]
    [MemberData(nameof(Outsiders))]
    public async Task Seul_le_compte_de_service_de_Communication_ouvre_les_routes_internes(string token)
    {
        var stay = new StayScenario(_api);
        using var outsider = _api.ClientFor(token);

        var menu = await outsider.GetAsync($"{Internal}/establishments/{stay.HotelId}/menu");
        var submit = await SubmitAsync(outsider, stay, Request(stay));

        Assert.Contains(menu.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
        Assert.Contains(submit.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
        Assert.Empty(await stay.HotelListAsync());
    }

    [Fact]
    public async Task Une_personne_nommee_comme_le_compte_de_service_n_entre_pas()
    {
        var claims = TestTokens.ServiceClaims(Communication);
        claims["preferred_username"] = "awa.traore";
        using var impostor = _api.ClientFor(TestTokens.Sign(claims));

        var response = await impostor.GetAsync($"{Internal}/establishments/{Guid.NewGuid()}/menu");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Le_compte_de_service_n_ouvre_aucune_route_du_voyageur_ni_de_l_hotel()
    {
        var stay = new StayScenario(_api);
        using var communication = CommunicationService();
        communication.DefaultRequestHeaders.Add("X-Establishment-Id", stay.HotelId.ToString());

        var guestRoute = await communication.GetAsync($"{stay.GuestRoute()}/requests");
        var hotelRoute = await communication.GetAsync($"{Prefix}/hotel/requests");
        var hotelMenu = await communication.GetAsync($"{Prefix}/hotel/menu");

        Assert.Equal(HttpStatusCode.Forbidden, guestRoute.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, hotelRoute.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, hotelMenu.StatusCode);
    }

    [Fact]
    public async Task Sans_configuration_aucun_compte_de_service_n_entre()
    {
        using var closed = new StayApi(_database);
        using var communication = closed.ClientFor(TestTokens.Service(Communication));

        var response = await communication.GetAsync($"{Internal}/establishments/{Guid.NewGuid()}/menu");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
