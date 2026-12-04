using System.Net;
using Atoo.StayServices.Tests.Endpoints;
using Atoo.StayServices.Tests.Support;

namespace Atoo.StayServices.Tests.Security;

/// <summary>
/// Les droits du personnel : le jeton dit QUI est l'employé, la copie locale
/// des droits dit ce qu'il peut faire, et dans QUEL hôtel. Ces tests passent
/// par une vraie route et une vraie base.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class PolicyTests(PostgresFixture database)
{
    private static readonly string HotelUrl = $"{StayScenario.Prefix}/hotel/requests";

    private static async Task<HttpResponseMessage> Get(HttpClient client, string? hotel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, HotelUrl);
        if (hotel is not null)
        {
            request.Headers.Add("X-Establishment-Id", hotel);
        }
        return await client.SendAsync(request);
    }

    /// <summary>Un employé avec son seul jeton : l'hôtel et les droits sont posés par chaque test.</summary>
    private static HttpClient Staff(StayApi api, Guid subject) =>
        api.ClientFor(TestTokens.Employee(hotelPublicId: null, subject: subject.ToString()));

    [Fact]
    public async Task Avec_le_droit_sur_l_hotel_de_l_en_tete_l_employe_entre()
    {
        using var api = new StayApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, ["stay.requests"]);

        Assert.Equal(HttpStatusCode.OK, (await Get(Staff(api, person), hotel.ToString())).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("7")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Sans_hotel_lisible_dans_l_en_tete_l_employe_est_refuse(string? header)
    {
        using var api = new StayApi(database);
        var person = Guid.NewGuid();
        await api.GrantAsync(Guid.NewGuid(), person, ["stay.requests"]);

        var response = await Get(Staff(api, person), header);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ESTABLISHMENT_REQUIRED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task L_hotel_ne_se_donne_pas_dans_l_URL_hors_du_temps_reel()
    {
        // Le paramètre d'URL n'est accepté que par le canal temps réel.
        using var api = new StayApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, ["stay.requests"]);

        var response = await Staff(api, person).GetAsync($"{HotelUrl}?establishmentId={hotel}");
        Assert.Equal("ESTABLISHMENT_REQUIRED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_employe_qui_met_l_hotel_d_un_autre_dans_l_en_tete_est_refuse()
    {
        using var api = new StayApi(database);
        var (mine, theirs, person) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(mine, person, ["stay.requests"], isOwner: true);

        var response = await Get(Staff(api, person), theirs.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ESTABLISHMENT_ACCESS_DENIED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Sans_droits_connus_pour_lui_l_employe_est_refuse()
    {
        // Le message de droits n'est pas (encore) arrivé : fermé par défaut.
        using var api = new StayApi(database);

        Assert.Equal(HttpStatusCode.Forbidden, (await Get(Staff(api, Guid.NewGuid()), Guid.NewGuid().ToString())).StatusCode);
    }

    [Fact]
    public async Task Sans_la_permission_stay_requests_l_employe_est_refuse()
    {
        // Une femme de chambre qui ne fait que décrocher, par exemple.
        using var api = new StayApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, ["calls.answer", "billing.collect"]);

        var response = await Get(Staff(api, person), hotel.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("INSUFFICIENT_PERMISSION", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Le_proprietaire_a_la_permission_sans_qu_elle_soit_ecrite()
    {
        using var api = new StayApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, [], isOwner: true);

        Assert.Equal(HttpStatusCode.OK, (await Get(Staff(api, person), hotel.ToString())).StatusCode);
    }

    [Fact]
    public async Task Un_acces_retire_ferme_la_porte_tout_de_suite()
    {
        using var api = new StayApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, ["stay.requests"], isOwner: true, revision: 1);
        using var client = Staff(api, person);
        Assert.Equal(HttpStatusCode.OK, (await Get(client, hotel.ToString())).StatusCode);

        await api.GrantAsync(hotel, person, ["stay.requests"], isOwner: true, revoked: true, revision: 2);

        // Même jeton, toujours valide : c'est la copie des droits qui décide.
        var response = await Get(client, hotel.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ESTABLISHMENT_ACCESS_DENIED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_ancien_message_arrive_en_retard_ne_rend_pas_des_droits_retires()
    {
        using var api = new StayApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, ["stay.requests"], revoked: true, revision: 5);

        // Révision 4, plus ancienne, qui donnait des droits : ignorée.
        var applied = await api.GrantAsync(hotel, person, ["stay.requests"], isOwner: true, revision: 4);

        Assert.False(applied);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(Staff(api, person), hotel.ToString())).StatusCode);
    }

    [Fact]
    public async Task Les_droits_d_un_hotel_ne_valent_pas_pour_un_autre()
    {
        // Même personne, deux hôtels : réception dans l'un, rien d'utile ici dans l'autre.
        using var api = new StayApi(database);
        var (first, second, person) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(first, person, ["stay.requests"]);
        await api.GrantAsync(second, person, ["rooms.view"]);
        using var client = Staff(api, person);

        Assert.Equal(HttpStatusCode.OK, (await Get(client, first.ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(client, second.ToString())).StatusCode);
    }

    [Fact]
    public async Task Un_voyageur_n_entre_pas_chez_l_hotel_meme_avec_l_en_tete()
    {
        using var api = new StayApi(database);
        using var guest = api.ClientFor(TestTokens.Client());

        Assert.Equal(HttpStatusCode.Forbidden, (await Get(guest, TestTokens.HotelPublicId)).StatusCode);
    }

    [Fact]
    public async Task Un_message_de_droits_incoherent_est_refuse_net()
    {
        using var api = new StayApi(database);

        await Assert.ThrowsAsync<ArgumentException>(() => api.GrantAsync(Guid.Empty, Guid.NewGuid(), ["stay.requests"]));
        await Assert.ThrowsAsync<ArgumentException>(() => api.GrantAsync(Guid.NewGuid(), Guid.NewGuid(), ["stay.requests"], revision: -1));
        await Assert.ThrowsAsync<ArgumentException>(() => api.GrantAsync(Guid.NewGuid(), Guid.NewGuid(), [new string('x', 101)]));
    }
}
