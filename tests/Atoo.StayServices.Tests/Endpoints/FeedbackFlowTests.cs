using System.Net;
using System.Net.Http.Json;
using Atoo.StayServices.Api.Endpoints;
using Atoo.StayServices.Api.Stays;
using Atoo.StayServices.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Atoo.StayServices.Tests.Endpoints;

[Collection(PostgresTestGroup.Name)]
public sealed class FeedbackFlowTests(PostgresFixture database) : IDisposable
{
    private readonly StayApi _api = new(database);

    public void Dispose() => _api.Dispose();

    private static Task<HttpResponseMessage> RateAsync(StayScenario stay, object body, HttpClient? by = null) =>
        (by ?? stay.Guest).PutAsJsonAsync($"{stay.GuestRoute()}/feedback", body);

    [Fact]
    public async Task Sans_avis_la_reponse_est_vide_pas_une_erreur()
    {
        var stay = new StayScenario(_api);

        var response = await stay.Guest.GetAsync($"{stay.GuestRoute()}/feedback");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Le_voyageur_note_son_sejour_puis_change_d_avis()
    {
        var stay = new StayScenario(_api);

        var first = await RateAsync(stay, new { rating = 3, comment = "Un peu bruyant" });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        _api.Clock.Advance(TimeSpan.FromHours(2));
        await RateAsync(stay, new { rating = 5, comment = (string?)null });

        var seen = await (await stay.Guest.GetAsync($"{stay.GuestRoute()}/feedback")).ReadAsync<FeedbackView>();
        Assert.Equal(5, seen.Rating);
        Assert.Null(seen.Comment);

        // Un seul avis par séjour en base.
        await using var db = database.NewContext();
        Assert.Equal(1, await db.StayFeedbacks.CountAsync(f => f.ReservationReference == stay.Reference));
    }

    [Fact]
    public async Task Pas_d_avis_avant_l_arrivee_mais_possible_apres_le_depart()
    {
        var stay = new StayScenario(_api, StayPresence.NotArrived);

        var early = await RateAsync(stay, new { rating = 5 });
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("STAY_NOT_STARTED", await early.ProblemCodeAsync());

        // Le départ arrive seul (l'arrivée a été perdue ou viendra plus tard) : séjour terminé, avis possible.
        await stay.DepartAsync();
        Assert.Equal(HttpStatusCode.OK, (await RateAsync(stay, new { rating = 5 })).StatusCode);
    }

    [Theory]
    [InlineData(0, "INVALID_RATING")]
    [InlineData(6, "INVALID_RATING")]
    [InlineData(null, "INVALID_RATING")]
    public async Task La_note_va_de_1_a_5(int? rating, string code)
    {
        var stay = new StayScenario(_api);

        var response = await RateAsync(stay, new { rating });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task On_ne_note_pas_le_sejour_d_un_autre_et_on_ne_lit_pas_son_avis()
    {
        var awa = new StayScenario(_api);
        await RateAsync(awa, new { rating = 2, comment = "Personnel" });
        var intruder = _api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        var write = await RateAsync(awa, new { rating = 1 }, intruder);
        var read = await intruder.GetAsync($"{awa.GuestRoute()}/feedback");

        // Même réponse qu'un séjour pas encore commencé : rien n'est révélé.
        Assert.Equal(HttpStatusCode.Conflict, write.StatusCode);
        Assert.Equal("STAY_NOT_STARTED", await write.ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        var mine = await (await awa.Guest.GetAsync($"{awa.GuestRoute()}/feedback")).ReadAsync<FeedbackView>();
        Assert.Equal(2, mine.Rating);
    }

    [Fact]
    public async Task La_reception_ne_voit_pas_l_avis_dans_la_fiche_de_la_reservation()
    {
        var stay = new StayScenario(_api);
        await stay.SubmittedAsync();
        await RateAsync(stay, new { rating = 2, comment = "Chambre bruyante" });

        var response = await stay.Reception.GetAsync($"{StayScenario.Prefix}/hotel/reservations/{stay.Reference}");
        var raw = await response.Content.ReadAsStringAsync();
        var file = System.Text.Json.JsonSerializer.Deserialize<ReservationFileView>(raw, Json.Options);

        // Les demandes restent ; l'avis, ni sa note ni son texte, n'est envoyé.
        Assert.Single(file!.Requests);
        Assert.Null(file.Feedback);
        Assert.DoesNotContain("Chambre bruyante", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deux_envois_au_meme_instant_un_seul_avis_et_aucune_erreur()
    {
        var stay = new StayScenario(_api);

        var both = await Task.WhenAll(
            RateAsync(stay, new { rating = 2 }),
            RateAsync(stay, new { rating = 4 }));

        Assert.All(both, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        await using var db = database.NewContext();
        Assert.Equal(1, await db.StayFeedbacks.CountAsync(f => f.ReservationReference == stay.Reference));
    }
}
