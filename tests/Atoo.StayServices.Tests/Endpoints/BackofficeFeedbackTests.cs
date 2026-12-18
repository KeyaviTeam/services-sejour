using System.Net;
using System.Net.Http.Json;
using Atoo.StayServices.Api.Endpoints;
using Atoo.StayServices.Api.Stays;
using Atoo.StayServices.Tests.Support;

namespace Atoo.StayServices.Tests.Endpoints;

/// <summary>
/// Les avis des voyageurs vont à l'équipe ATOO, dans le back-office
/// (permission <c>platform.reservations.read</c>), pas à un autre public.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class BackofficeFeedbackTests(PostgresFixture database) : IDisposable
{
    private const string Route = $"{StayScenario.Prefix}/backoffice/feedback";
    private static readonly string[] ReadReservations = ["platform.reservations.read"];
    private static readonly string[] OtherPermissions = ["establishments.read", "platform.settings.manage"];

    private readonly StayApi _api = new(database);

    public void Dispose() => _api.Dispose();

    /// <summary>Un membre d'ATOO, avec ses droits recopiés par le message <c>backoffice.access.updated</c>.</summary>
    private async Task<HttpClient> AgentAsync(string[] permissions, bool revoked = false, int revision = 1, Guid? subject = null)
    {
        var id = subject ?? Guid.NewGuid();
        await _api.PublishAsync("backoffice.access.updated", new { subject = id, role = "SUPPORT", permissions, revoked, revision });
        return _api.ClientFor(TestTokens.Sign(TestTokens.StaffClaims(id.ToString(), application: "atoo-backoffice", role: "atoo-admin")));
    }

    private static async Task RateAsync(StayScenario stay, int rating, string? comment) =>
        Assert.Equal(HttpStatusCode.OK, (await stay.Guest.PutAsJsonAsync($"{stay.GuestRoute()}/feedback", new { rating, comment })).StatusCode);

    [Fact]
    public async Task L_equipe_ATOO_lit_les_avis_avec_le_sejour()
    {
        var inHouse = new StayScenario(_api);
        var departed = new StayScenario(_api, StayPresence.Departed);
        await RateAsync(inHouse, 2, "À améliorer : Bruit.");
        await RateAsync(departed, 5, null);
        var agent = await AgentAsync(ReadReservations);

        var all = await (await agent.GetAsync(Route)).ReadAsync<List<BackofficeFeedbackView>>();

        var bruit = Assert.Single(all, f => f.Reference == inHouse.Reference);
        Assert.Equal(2, bruit.Rating);
        Assert.Equal("À améliorer : Bruit.", bruit.Comment);
        Assert.Equal(inHouse.HotelId, bruit.EstablishmentId);
        Assert.Equal("Awa Traoré", bruit.GuestName);
        Assert.Equal(StayPresence.InHouse, bruit.Presence);
        Assert.NotNull(bruit.CheckedInAt);

        var parti = Assert.Single(all, f => f.Reference == departed.Reference);
        Assert.Null(parti.Comment);
        Assert.Equal(StayPresence.Departed, parti.Presence);
    }

    private const string Reviews = $"{StayScenario.Prefix}/backoffice/reviews";
    private static readonly string[] NoisyTags = ["bruit", "equipements"];
    private static readonly string[] UnknownTags = ["piscine_geante"];

    [Fact]
    public async Task La_liste_v1_est_groupee_avec_les_points_a_part()
    {
        var stay = new StayScenario(_api);
        Assert.Equal(HttpStatusCode.OK, (await stay.Guest.PutAsJsonAsync($"{stay.GuestRoute()}/feedback",
            new { rating = 2, comment = "La clim fait du bruit", tags = NoisyTags })).StatusCode);
        var agent = await AgentAsync(ReadReservations);

        var page = await (await agent.GetAsync($"{Reviews}?establishmentId={stay.HotelId}")).ReadAsync<PageView<StayReviewView>>();

        Assert.Equal(1, page.Total);
        Assert.Null(page.NextCursor);
        var review = Assert.Single(page.Items);
        Assert.Equal(["bruit", "equipements"], review.Tags);
        Assert.Equal("La clim fait du bruit", review.Comment);
        Assert.Equal(ReviewMoment.During, review.Moment);
        Assert.Equal(stay.Reference, review.Reservation.Reference);
        Assert.Equal(StayPresence.InHouse, review.Reservation.Presence);
        Assert.Equal(stay.HotelId, review.Establishment.Id);
        Assert.Equal("Awa Traoré", review.Guest.DisplayName);

        // Le voyageur relit son avis avec ses points.
        var mine = await (await stay.Guest.GetAsync($"{stay.GuestRoute()}/feedback")).ReadAsync<FeedbackView>();
        Assert.Equal(["bruit", "equipements"], mine.Tags);
    }

    [Fact]
    public async Task La_liste_v1_se_lit_page_par_page()
    {
        var first = new StayScenario(_api);
        var second = new StayScenario(_api, hotelId: first.HotelId);
        await RateAsync(first, 4, null);
        _api.Clock.Advance(TimeSpan.FromMinutes(1));
        await RateAsync(second, 5, null);
        var agent = await AgentAsync(ReadReservations);

        var one = await (await agent.GetAsync($"{Reviews}?establishmentId={first.HotelId}&limit=1")).ReadAsync<PageView<StayReviewView>>();
        Assert.Equal(2, one.Total);
        Assert.Equal(second.Reference, Assert.Single(one.Items).Reservation.Reference);
        Assert.NotNull(one.NextCursor);

        var two = await (await agent.GetAsync($"{Reviews}?establishmentId={first.HotelId}&limit=1&cursor={one.NextCursor}")).ReadAsync<PageView<StayReviewView>>();
        Assert.Equal(first.Reference, Assert.Single(two.Items).Reservation.Reference);
        Assert.Null(two.NextCursor);
    }

    [Theory]
    [InlineData("?limit=0")]
    [InlineData("?limit=1001")]
    [InlineData("?cursor=pas-un-curseur")]
    [InlineData("?cursor=bzotMQ")]
    public async Task Une_page_ou_un_curseur_invalide_est_refuse(string query)
    {
        var agent = await AgentAsync(ReadReservations);

        Assert.Equal(HttpStatusCode.BadRequest, (await agent.GetAsync(Reviews + query)).StatusCode);
    }

    [Fact]
    public async Task Un_point_inconnu_est_refuse_a_l_envoi()
    {
        var stay = new StayScenario(_api);

        var response = await stay.Guest.PutAsJsonAsync($"{stay.GuestRoute()}/feedback", new { rating = 4, tags = UnknownTags });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task La_liste_v1_garde_les_memes_droits()
    {
        var stay = new StayScenario(_api);
        var other = await AgentAsync(OtherPermissions);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _api.CreateClient().GetAsync(Reviews)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stay.Guest.GetAsync(Reviews)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stay.Reception.GetAsync(Reviews)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(Reviews)).StatusCode);
    }

    [Fact]
    public async Task Le_filtre_par_hotel_et_la_periode_sont_respectes()
    {
        var palmeraie = new StayScenario(_api);
        var belleCote = new StayScenario(_api);
        await RateAsync(palmeraie, 4, null);
        await RateAsync(belleCote, 1, "Propreté.");
        var agent = await AgentAsync(ReadReservations);

        var one = await (await agent.GetAsync($"{Route}?establishmentId={belleCote.HotelId}")).ReadAsync<List<BackofficeFeedbackView>>();
        Assert.Equal(belleCote.Reference, Assert.Single(one).Reference);

        // Un avis plus vieux que la période n'est plus rendu.
        _api.Clock.Advance(TimeSpan.FromDays(8));
        var week = await (await agent.GetAsync($"{Route}?days=7&establishmentId={belleCote.HotelId}")).ReadAsync<List<BackofficeFeedbackView>>();
        Assert.Empty(week);
        var month = await (await agent.GetAsync($"{Route}?days=30&establishmentId={belleCote.HotelId}")).ReadAsync<List<BackofficeFeedbackView>>();
        Assert.Single(month);
    }

    [Theory]
    [InlineData("?days=0")]
    [InlineData("?days=366")]
    [InlineData("?days=-5")]
    [InlineData("?establishmentId=00000000-0000-0000-0000-000000000000")]
    public async Task Une_periode_ou_un_hotel_invalide_est_refuse(string query)
    {
        var agent = await AgentAsync(ReadReservations);

        var response = await agent.GetAsync(Route + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Sans_jeton_la_lecture_est_refusee()
    {
        var anonymous = _api.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task Ni_le_voyageur_ni_l_hotel_ne_lisent_la_liste()
    {
        var stay = new StayScenario(_api);
        await RateAsync(stay, 3, null);
        var owner = _api.ClientFor(TestTokens.Employee(stay.HotelId.ToString(), isOwner: true, subject: Guid.NewGuid().ToString()));

        Assert.Equal(HttpStatusCode.Forbidden, (await stay.Guest.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stay.Reception.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync(Route)).StatusCode);
    }

    [Fact]
    public async Task Un_membre_ATOO_sans_la_permission_ou_retire_est_refuse()
    {
        var subject = Guid.NewGuid();
        var unknown = _api.ClientFor(TestTokens.AtooAgent());
        Assert.Equal(HttpStatusCode.Forbidden, (await unknown.GetAsync(Route)).StatusCode);

        var other = await AgentAsync(OtherPermissions);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(Route)).StatusCode);

        var agent = await AgentAsync(ReadReservations, subject: subject);
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync(Route)).StatusCode);

        // Droits retirés : refusé tout de suite, sans attendre l'expiration du jeton.
        await AgentAsync([], revoked: true, revision: 2, subject: subject);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync(Route)).StatusCode);
    }
}
