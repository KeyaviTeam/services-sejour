using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Endpoints;
using Atoo.StayServices.Api.Realtime;
using Atoo.StayServices.Api.Stays;
using Atoo.StayServices.Tests.Support;

namespace Atoo.StayServices.Tests.Endpoints;

/// <summary>
/// Les demandes de bout en bout : vraie chaîne HTTP, vraie sécurité, vrai
/// PostgreSQL, séjours reçus par les vrais messages. Seuls le temps réel et
/// l'horloge sont simulés.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class RequestFlowTests(PostgresFixture database) : IDisposable
{
    private readonly StayApi _api = new(database);

    public void Dispose() => _api.Dispose();

    [Fact]
    public async Task Le_voyageur_demande_la_reception_la_voit_avec_son_nom_et_sa_chambre()
    {
        var stay = new StayScenario(_api);

        var response = await stay.SubmitAsync("HOUSEKEEPING", "  Des serviettes propres  ");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.ReadAsync<GuestRequestView>();
        Assert.Equal(ServiceStatus.Pending, created.Status);
        Assert.Equal(ServiceCategory.Housekeeping, created.Category);
        Assert.Equal("Ménage et linge", created.CategoryLabel);
        Assert.Equal("Des serviettes propres", created.Message);
        Assert.Equal("204", created.RoomCodes);
        Assert.Equal("XOF", created.Currency);
        Assert.EndsWith($"/requests/{created.PublicId}", response.Headers.Location!.ToString(), StringComparison.Ordinal);

        var inHotel = Assert.Single(await stay.HotelListAsync());
        Assert.Equal(created.PublicId, inHotel.PublicId);
        Assert.Equal("Awa Traoré", inHotel.GuestName);
        Assert.Equal(stay.Reference, inHotel.ReservationReference);
        Assert.Equal("APP", inHotel.Source);

        // Les deux côtés sont prévenus en direct, chacun dans SON groupe.
        var sent = Assert.Single(_api.Notifier.For(created.PublicId));
        Assert.Equal(RequestChange.Created, sent.Change);
        Assert.Equal(stay.GuestId, sent.GuestId);
        Assert.Equal(stay.HotelId, sent.HotelId);
    }

    [Fact]
    public async Task La_reception_saisit_une_demande_pour_un_client_installe()
    {
        var stay = new StayScenario(_api);

        var response = await stay.Reception.PostAsJsonAsync($"{StayScenario.Prefix}/hotel/requests",
            new { reference = stay.Reference, category = "HOUSEKEEPING", message = "  Oreiller en plus (appel du client)  ", assignee = "Koffi" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.ReadAsync<HotelRequestView>();
        Assert.Equal(ServiceStatus.Pending, created.Status);
        Assert.Equal("Oreiller en plus (appel du client)", created.Message);
        Assert.Equal("Koffi", created.Assignee);
        Assert.Equal(HotelRequestView.FromDesk, created.Source);
        Assert.Equal(created.PublicId, Assert.Single(await stay.HotelListAsync()).PublicId);
        // Le client la retrouve dans son appli.
        Assert.Equal(created.PublicId, Assert.Single(await stay.GuestListAsync()).PublicId);
    }

    [Fact]
    public async Task Deux_chambres_la_demande_dit_laquelle()
    {
        var stay = new StayScenario(_api);
        await _api.PublishAsync("stay.checked_in",
            TestMessages.CheckedIn(stay.ReservationId, stay.Reference, stay.HotelId, stay.GuestId, rooms: ["101", "102"], guestName: "Awa Traoré"));

        // Le voyageur voit ses deux chambres pour choisir.
        var rooms = await (await stay.Guest.GetAsync($"{stay.GuestRoute()}/rooms")).ReadAsync<List<string>>();
        Assert.Equal(["101", "102"], rooms);

        var chosen = await stay.Guest.PostAsJsonAsync($"{stay.GuestRoute()}/requests", new { category = "HOUSEKEEPING", message = "Serviettes", room = "102" });
        Assert.Equal(HttpStatusCode.Created, chosen.StatusCode);
        Assert.Equal("102", (await chosen.ReadAsync<GuestRequestView>()).RoomCodes);

        // Sans chambre (appli plus ancienne) : les deux, comme avant.
        var both = await stay.Guest.PostAsJsonAsync($"{stay.GuestRoute()}/requests", new { category = "HOUSEKEEPING", message = "Oreillers" });
        Assert.Equal("101, 102", (await both.ReadAsync<GuestRequestView>()).RoomCodes);

        // Une chambre qui n'est pas du séjour : refusée.
        var stranger = await stay.Guest.PostAsJsonAsync($"{stay.GuestRoute()}/requests", new { category = "HOUSEKEEPING", message = "Serviettes", room = "305" });
        Assert.Equal(HttpStatusCode.BadRequest, stranger.StatusCode);

        // La réception saisit pour la chambre de la ligne choisie.
        var desk = await stay.Reception.PostAsJsonAsync($"{StayScenario.Prefix}/hotel/requests",
            new { reference = stay.Reference, category = "ROOM_SERVICE", message = "Eau", room = "101" });
        Assert.Equal("101", (await desk.ReadAsync<HotelRequestView>()).RoomCodes);
    }

    [Fact]
    public async Task La_reception_ne_saisit_rien_pour_un_client_pas_arrive_ni_pour_un_autre_hotel()
    {
        var expected = new StayScenario(_api, StayPresence.NotArrived);
        var notYet = await expected.Reception.PostAsJsonAsync($"{StayScenario.Prefix}/hotel/requests",
            new { reference = expected.Reference, category = "HOUSEKEEPING", message = "Serviettes" });
        Assert.Equal(HttpStatusCode.Conflict, notYet.StatusCode);

        var stay = new StayScenario(_api);
        var other = new StayScenario(_api);
        var elsewhere = await other.Reception.PostAsJsonAsync($"{StayScenario.Prefix}/hotel/requests",
            new { reference = stay.Reference, category = "HOUSEKEEPING", message = "Serviettes" });
        Assert.Equal(HttpStatusCode.Conflict, elsewhere.StatusCode);
        Assert.Empty(await stay.HotelListAsync());
    }

    [Fact]
    public async Task Rubriques_et_statuts_s_ecrivent_comme_les_applications_les_lisent()
    {
        var stay = new StayScenario(_api);
        var response = await stay.SubmitAsync("ROOM_SERVICE");

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal("ROOM_SERVICE", json.RootElement.GetProperty("category").GetString());
        Assert.Equal("PENDING", json.RootElement.GetProperty("status").GetString());
        Assert.True(json.RootElement.TryGetProperty("publicId", out _));
        // Le voyageur ne voit rien de l'organisation interne de l'hôtel.
        Assert.False(json.RootElement.TryGetProperty("assignee", out _));
        Assert.False(json.RootElement.TryGetProperty("guestName", out _));
    }

    [Fact]
    public async Task Parcours_complet_le_voyageur_suit_sa_commande_et_son_montant()
    {
        var stay = new StayScenario(_api);
        var request = await stay.SubmittedAsync();

        var accepted = await stay.HotelAsync("accept", request.PublicId, new { note = "Dans 20 minutes", amount = 3500, delayMinutes = 20, assignee = "Koffi" });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.Equal("Koffi", (await accepted.ReadAsync<HotelRequestView>()).Assignee);

        // Le prix vient de l'hôtel : le voyageur le confirme avant que rien n'avance.
        Assert.Equal(HttpStatusCode.OK, (await stay.Guest.PostAsync($"{stay.GuestRoute()}/requests/{request.PublicId}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stay.HotelAsync("start", request.PublicId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stay.HotelAsync("done", request.PublicId)).StatusCode);

        var seen = Assert.Single(await stay.GuestListAsync());
        Assert.Equal(ServiceStatus.Done, seen.Status);
        Assert.Equal(3500m, seen.Amount);
        Assert.Equal(20, seen.DelayMinutes);
        Assert.Equal("Dans 20 minutes", seen.HotelNote);
        Assert.NotNull(seen.AcceptedAt);
        Assert.NotNull(seen.StartedAt);
        Assert.NotNull(seen.DoneAt);

        Assert.Equal(
            [RequestChange.Created, RequestChange.Accepted, RequestChange.Approved, RequestChange.Started, RequestChange.Done],
            _api.Notifier.For(request.PublicId).Select(s => s.Change));
    }

    [Theory]
    [InlineData(StayPresence.NotArrived)]
    [InlineData(StayPresence.Departed)]
    public async Task Pas_de_demande_avant_l_arrivee_ni_apres_le_depart(StayPresence presence)
    {
        var stay = new StayScenario(_api, presence);

        var response = await stay.SubmitAsync();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("STAY_NOT_IN_HOUSE", await response.ProblemCodeAsync());
        Assert.Empty(await stay.GuestListAsync());
        Assert.Empty(await stay.HotelListAsync());
    }

    [Fact]
    public async Task Le_sejour_d_un_autre_voyageur_repond_comme_un_sejour_pas_commence()
    {
        var awa = new StayScenario(_api);
        var intruder = _api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));
        var unknown = new StayScenario(_api, StayPresence.NotArrived);

        var foreign = await awa.SubmitAsync(by: intruder);
        var notArrived = await unknown.SubmitAsync();

        // Même statut, même code, même message : le curieux n'apprend pas
        // que la référence existe et appartient à quelqu'un.
        Assert.Equal(HttpStatusCode.Conflict, foreign.StatusCode);
        Assert.Equal("STAY_NOT_IN_HOUSE", await foreign.ProblemCodeAsync());
        Assert.Equal(notArrived.StatusCode, foreign.StatusCode);
        Assert.Equal(await MessageOf(notArrived), await MessageOf(foreign));
        Assert.Empty(await awa.HotelListAsync());
    }

    private static async Task<string?> MessageOf(HttpResponseMessage response)
    {
        using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("message").GetString();
    }

    [Theory]
    [InlineData("", "REQUEST_EMPTY")]
    [InlineData("   ", "REQUEST_EMPTY")]
    public async Task Une_demande_vide_est_refusee(string message, string code)
    {
        var stay = new StayScenario(_api);

        var response = await stay.SubmitAsync(message: message);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Une_demande_trop_longue_est_refusee()
    {
        var stay = new StayScenario(_api);

        var response = await stay.SubmitAsync(message: new string('a', RequestRules.MessageMaxLength + 1));

        Assert.Equal("REQUEST_TOO_LONG", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Sans_corps_la_demande_est_refusee_proprement()
    {
        var stay = new StayScenario(_api);

        using var empty = new StringContent("", System.Text.Encoding.UTF8, "application/json");
        var response = await stay.Guest.PostAsync($"{stay.GuestRoute()}/requests", empty);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_REQUEST", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Le_texte_est_garde_tel_quel_et_rendu_comme_du_texte()
    {
        var stay = new StayScenario(_api);
        const string hostile = "<script>alert('x')</script> ' OR 1=1 --";

        await stay.SubmittedAsync(message: hostile);

        Assert.Equal(hostile, Assert.Single(await stay.HotelListAsync()).Message);
    }

    [Fact]
    public async Task Au_dela_de_5_demandes_en_attente_le_voyageur_patiente()
    {
        var stay = new StayScenario(_api);
        var first = await stay.SubmittedAsync();
        for (var i = 1; i < RequestRules.MaxPendingPerStay; i++)
        {
            await stay.SubmittedAsync();
        }

        var refused = await stay.SubmitAsync();
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("TOO_MANY_PENDING_REQUESTS", await refused.ProblemCodeAsync());

        // Dès que l'hôtel en prend une en charge, une place se libère.
        await stay.HotelAsync("accept", first.PublicId);
        Assert.Equal(HttpStatusCode.Created, (await stay.SubmitAsync()).StatusCode);
    }

    [Fact]
    public async Task Le_voyageur_annule_avant_la_prise_en_charge_pas_apres()
    {
        var stay = new StayScenario(_api);
        var first = await stay.SubmittedAsync();
        var second = await stay.SubmittedAsync();

        var cancelled = await stay.Guest.PostAsync($"{stay.GuestRoute()}/requests/{first.PublicId}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal(ServiceStatus.Cancelled, (await cancelled.ReadAsync<GuestRequestView>()).Status);

        await stay.HotelAsync("accept", second.PublicId);
        var tooLate = await stay.Guest.PostAsync($"{stay.GuestRoute()}/requests/{second.PublicId}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, tooLate.StatusCode);
        Assert.Equal("REQUEST_STATUS_CONFLICT", await tooLate.ProblemCodeAsync());
    }

    [Fact]
    public async Task On_n_annule_pas_la_demande_d_un_autre_ni_par_une_autre_reservation()
    {
        var awa = new StayScenario(_api);
        var other = new StayScenario(_api);
        var request = await awa.SubmittedAsync();

        // Autre voyageur, même référence dans l'URL.
        var byOther = await other.Guest.PostAsync($"{awa.GuestRoute()}/requests/{request.PublicId}/cancel", null);
        // Bon voyageur, mais la demande citée sous une autre de ses réservations.
        var wrongStay = await awa.Guest.PostAsync($"{awa.GuestRoute(other.Reference)}/requests/{request.PublicId}/cancel", null);

        Assert.Equal(HttpStatusCode.NotFound, byOther.StatusCode);
        Assert.Equal("REQUEST_NOT_FOUND", await byOther.ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.NotFound, wrongStay.StatusCode);
        Assert.Equal(ServiceStatus.Pending, Assert.Single(await awa.GuestListAsync()).Status);
    }

    [Fact]
    public async Task Un_voyageur_ne_voit_jamais_les_demandes_d_un_autre()
    {
        var awa = new StayScenario(_api);
        await awa.SubmittedAsync();
        var intruder = _api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        var list = await (await intruder.GetAsync($"{awa.GuestRoute()}/requests")).ReadAsync<List<GuestRequestView>>();

        Assert.Empty(list);
    }

    [Fact]
    public async Task La_reference_se_lit_sans_tenir_compte_des_majuscules()
    {
        var stay = new StayScenario(_api);
        await stay.SubmittedAsync();

        var lower = await (await stay.Guest.GetAsync($"{stay.GuestRoute(stay.Reference.ToLowerInvariant())}/requests"))
            .ReadAsync<List<GuestRequestView>>();

        Assert.Single(lower);
    }

    [Theory]
    [InlineData("ATOO%2F..%2Fadmin")]
    [InlineData("ATOO%20123")]
    public async Task Une_reference_hors_format_est_refusee(string reference)
    {
        var stay = new StayScenario(_api);

        var response = await stay.Guest.GetAsync($"{StayScenario.Prefix}/client/stays/{reference}/requests");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Apres_le_depart_plus_de_demande_et_celles_encore_ouvertes_sont_annulees()
    {
        var stay = new StayScenario(_api);
        var request = await stay.SubmittedAsync();
        await stay.DepartAsync();

        var refused = await stay.SubmitAsync();
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("STAY_NOT_IN_HOUSE", await refused.ProblemCodeAsync());

        // Les demandes restent lisibles des deux côtés, mais la demande encore
        // ouverte est annulée par la fin du séjour : plus rien à traiter.
        Assert.Equal(ServiceStatus.Cancelled, Assert.Single(await stay.GuestListAsync()).Status);
        Assert.Equal(ServiceStatus.Cancelled, Assert.Single(await stay.HotelListAsync()).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await stay.HotelAsync("accept", request.PublicId)).StatusCode);
    }

    [Fact]
    public async Task Un_refus_exige_une_raison_que_le_voyageur_lit()
    {
        var stay = new StayScenario(_api);
        var request = await stay.SubmittedAsync();

        var silent = await stay.HotelAsync("decline", request.PublicId, new { note = "  " });
        Assert.Equal(HttpStatusCode.BadRequest, silent.StatusCode);
        Assert.Equal("DECLINE_REASON_REQUIRED", await silent.ProblemCodeAsync());

        await stay.HotelAsync("decline", request.PublicId, new { note = "Cuisine fermée après 23 h" });

        var seen = Assert.Single(await stay.GuestListAsync());
        Assert.Equal(ServiceStatus.Declined, seen.Status);
        Assert.Equal("Cuisine fermée après 23 h", seen.HotelNote);
    }

    [Theory]
    [InlineData(-1, "INVALID_AMOUNT")]
    [InlineData(1500.5, "INVALID_AMOUNT")]
    public async Task Un_montant_invalide_est_refuse_et_la_demande_reste_en_attente(double amount, string code)
    {
        var stay = new StayScenario(_api);
        var request = await stay.SubmittedAsync();

        var response = await stay.HotelAsync("accept", request.PublicId, new { amount });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, await response.ProblemCodeAsync());
        Assert.Equal(ServiceStatus.Pending, Assert.Single(await stay.GuestListAsync()).Status);
    }

    [Fact]
    public async Task Confier_une_demande_ne_derange_que_la_reception()
    {
        var stay = new StayScenario(_api);
        var request = await stay.SubmittedAsync();

        var response = await stay.Reception.PatchAsJsonAsync($"{StayScenario.Prefix}/hotel/requests/{request.PublicId}", new { assignee = "Mariam" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Mariam", (await response.ReadAsync<HotelRequestView>()).Assignee);
        Assert.Equal(RequestChange.Assigned, _api.Notifier.For(request.PublicId).Last().Change);
        Assert.Equal(ServiceStatus.Pending, Assert.Single(await stay.GuestListAsync()).Status);
    }

    [Fact]
    public async Task La_reception_voit_les_demandes_ouvertes_et_les_closes_de_moins_de_24_h()
    {
        var stay = new StayScenario(_api);
        var open = await stay.SubmittedAsync();
        var closed = await stay.SubmittedAsync();
        await stay.HotelAsync("done", closed.PublicId);

        Assert.Equal(2, (await stay.HotelListAsync()).Count);

        _api.Clock.Advance(TimeSpan.FromHours(25));

        var remaining = Assert.Single(await stay.HotelListAsync());
        Assert.Equal(open.PublicId, remaining.PublicId);
        // Le voyageur, lui, garde tout l'historique de son séjour.
        Assert.Equal(2, (await stay.GuestListAsync()).Count);
    }

    [Fact]
    public async Task Un_autre_hotel_ne_voit_ni_ne_traite_les_demandes()
    {
        var stay = new StayScenario(_api);
        var request = await stay.SubmittedAsync();
        await stay.Guest.PutAsJsonAsync($"{stay.GuestRoute()}/feedback", new { rating = 2, comment = "Avis privé" });
        var otherHotel = _api.ClientFor(TestTokens.Employee(Guid.NewGuid().ToString(), isOwner: true));

        Assert.Empty(await stay.HotelListAsync(otherHotel));

        var accept = await stay.HotelAsync("accept", request.PublicId, by: otherHotel);
        Assert.Equal(HttpStatusCode.NotFound, accept.StatusCode);
        Assert.Equal("REQUEST_NOT_FOUND", await accept.ProblemCodeAsync());

        var file = await (await otherHotel.GetAsync($"{StayScenario.Prefix}/hotel/reservations/{stay.Reference}")).ReadAsync<ReservationFileView>();
        Assert.Empty(file.Requests);
        Assert.Null(file.Feedback);

        Assert.Equal(ServiceStatus.Pending, Assert.Single(await stay.GuestListAsync()).Status);
    }

    [Fact]
    public async Task Une_demande_inconnue_est_introuvable()
    {
        var stay = new StayScenario(_api);

        var response = await stay.HotelAsync("accept", Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("REQUEST_NOT_FOUND", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Deux_collegues_acceptent_au_meme_instant_un_seul_l_emporte()
    {
        var stay = new StayScenario(_api);
        var request = await stay.SubmittedAsync();
        var colleague = stay.Colleague();

        var both = await Task.WhenAll(
            stay.HotelAsync("accept", request.PublicId, new { assignee = "Koffi" }),
            stay.HotelAsync("accept", request.PublicId, new { assignee = "Mariam" }, colleague));

        Assert.Single(both, r => r.StatusCode == HttpStatusCode.OK);
        var loser = Assert.Single(both, r => r.StatusCode != HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
        Assert.Equal("REQUEST_STATUS_CONFLICT", await loser.ProblemCodeAsync());
        Assert.Single(_api.Notifier.For(request.PublicId), s => s.Change == RequestChange.Accepted);
    }

    [Fact]
    public async Task Le_voyageur_annule_pendant_que_l_hotel_accepte_l_etat_reste_coherent()
    {
        var stay = new StayScenario(_api);
        var request = await stay.SubmittedAsync();

        var both = await Task.WhenAll(
            stay.Guest.PostAsync($"{stay.GuestRoute()}/requests/{request.PublicId}/cancel", null),
            stay.HotelAsync("accept", request.PublicId));

        // Exactement un des deux passe ; l'autre reçoit un refus clair, jamais une 500.
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.Conflict);
        var final = Assert.Single(await stay.GuestListAsync()).Status;
        Assert.Contains(final, new[] { ServiceStatus.Cancelled, ServiceStatus.Accepted });
    }

    [Fact]
    public async Task Une_panne_du_temps_reel_ne_fait_pas_echouer_un_changement_enregistre()
    {
        var stay = new StayScenario(_api);
        var request = await stay.SubmittedAsync();
        _api.Notifier.IsBroken = true;
        try
        {
            var response = await stay.HotelAsync("accept", request.PublicId);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            _api.Notifier.IsBroken = false;
        }
        Assert.Equal(ServiceStatus.Accepted, Assert.Single(await stay.GuestListAsync()).Status);
    }
}
