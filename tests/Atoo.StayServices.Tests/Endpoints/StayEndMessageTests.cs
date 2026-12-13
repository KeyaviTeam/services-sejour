using System.Net;
using System.Net.Http.Json;
using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Messaging;
using Atoo.StayServices.Api.Realtime;
using Atoo.StayServices.Api.Stays;
using Atoo.StayServices.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Atoo.StayServices.Tests.Endpoints;

/// <summary>
/// Fin du séjour pour le voyageur : <c>stay.departure_passed</c> (heure de
/// départ passée sans départ enregistré), <c>stay.checked_out</c> (départ
/// enregistré) et <c>stay.extended</c> (prolongation, qui rouvre le séjour).
/// On vérifie ce qui se ferme et se rouvre, les demandes annulées (et celles
/// qui ne bougent pas), l'ordre de livraison, les doublons, et qu'un message
/// ne touche jamais au séjour d'un autre.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class StayEndMessageTests(PostgresFixture database) : IDisposable
{
    private readonly StayApi _api = new(database);

    public void Dispose() => _api.Dispose();

    /// <summary>Heure de départ de référence : celle du contrat d'exemple, à l'heure près.</summary>
    private static readonly DateTimeOffset Departure = new(DateTime.UtcNow.Date.AddHours(10), TimeSpan.Zero);

    private Task<MessageOutcome> DeparturePassedAsync(StayScenario stay, DateTimeOffset departureAt, Guid? messageId = null, Guid? hotel = null) =>
        _api.PublishAsync("stay.departure_passed",
            TestMessages.DeparturePassed(stay.ReservationId, stay.Reference, hotel ?? stay.HotelId, stay.GuestId, departureAt), messageId);

    private Task<MessageOutcome> ExtendAsync(StayScenario stay, DateTimeOffset departureAt, Guid? messageId = null) =>
        _api.PublishAsync("stay.extended",
            TestMessages.Extended(stay.ReservationId, stay.Reference, stay.HotelId, stay.GuestId, departureAt), messageId);


    /// <summary>Des demandes dans tous les états : en attente, acceptée, en cours, terminée, refusée.</summary>
    private static async Task<Dictionary<ServiceStatus, Guid>> RequestsInEveryStateAsync(StayScenario stay)
    {
        var pending = await stay.SubmittedAsync(message: "Deux serviettes");
        var accepted = await stay.SubmittedAsync(message: "Un taxi à 18 h");
        var started = await stay.SubmittedAsync(message: "Ménage de la chambre");
        var done = await stay.SubmittedAsync(message: "Une bouteille d'eau");
        var declined = await stay.SubmittedAsync(message: "Un dîner à 2 h du matin");

        Assert.Equal(HttpStatusCode.OK, (await stay.HotelAsync("accept", accepted.PublicId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stay.HotelAsync("start", started.PublicId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stay.HotelAsync("done", done.PublicId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stay.HotelAsync("decline", declined.PublicId, new { note = "Cuisine fermée" })).StatusCode);

        return new()
        {
            [ServiceStatus.Pending] = pending.PublicId,
            [ServiceStatus.Accepted] = accepted.PublicId,
            [ServiceStatus.InProgress] = started.PublicId,
            [ServiceStatus.Done] = done.PublicId,
            [ServiceStatus.Declined] = declined.PublicId,
        };
    }

    private static async Task<Dictionary<Guid, ServiceStatus>> HotelStatusesAsync(StayScenario stay) =>
        (await stay.HotelListAsync()).ToDictionary(r => r.PublicId, r => r.Status);

    [Fact]
    public async Task L_heure_de_depart_passee_annule_les_demandes_ouvertes_et_ferme_demandes_et_commandes()
    {
        var stay = new StayScenario(_api);
        var requests = await RequestsInEveryStateAsync(stay);

        Assert.Equal(MessageOutcome.Processed, await DeparturePassedAsync(stay, Departure));

        // La réception voit « annulée » pour tout ce qui était ouvert ; le reste ne bouge pas.
        var seen = await HotelStatusesAsync(stay);
        Assert.Equal(ServiceStatus.Cancelled, seen[requests[ServiceStatus.Pending]]);
        Assert.Equal(ServiceStatus.Cancelled, seen[requests[ServiceStatus.Accepted]]);
        Assert.Equal(ServiceStatus.Cancelled, seen[requests[ServiceStatus.InProgress]]);
        Assert.Equal(ServiceStatus.Done, seen[requests[ServiceStatus.Done]]);
        Assert.Equal(ServiceStatus.Declined, seen[requests[ServiceStatus.Declined]]);

        // Annoncé en direct, une fois par demande annulée, après l'enregistrement.
        foreach (var status in new[] { ServiceStatus.Pending, ServiceStatus.Accepted, ServiceStatus.InProgress })
        {
            Assert.Single(_api.Notifier.For(requests[status]), s => s.Change == RequestChange.Cancelled && s.Status == ServiceStatus.Cancelled);
        }
        Assert.DoesNotContain(_api.Notifier.For(requests[ServiceStatus.Done]), s => s.Change == RequestChange.Cancelled);

        // Le voyageur ne peut plus rien demander ni ouvrir la carte (la commande
        // sur la carte : MenuFlowTests, qui a des services à prix fixé).
        Assert.Equal("STAY_NOT_IN_HOUSE", await (await stay.SubmitAsync()).ProblemCodeAsync());
        Assert.Equal("STAY_NOT_IN_HOUSE", await (await stay.Guest.GetAsync($"{stay.GuestRoute()}/menu")).ProblemCodeAsync());

        // L'hôtel non plus ne fait plus avancer une demande annulée.
        Assert.Equal(HttpStatusCode.Conflict, (await stay.HotelAsync("done", requests[ServiceStatus.InProgress])).StatusCode);

        // L'heure de départ est notée sur le séjour local.
        await using var db = database.NewContext();
        var stored = await db.Stays.AsNoTracking().SingleAsync(s => s.ReservationId == stay.ReservationId);
        Assert.Equal(Departure, stored.DepartureAt);
        Assert.Equal(StayPresence.Departed, stored.Presence);
    }

    [Fact]
    public async Task Le_depart_enregistre_annule_aussi_les_demandes_ouvertes()
    {
        var stay = new StayScenario(_api);
        var requests = await RequestsInEveryStateAsync(stay);

        await stay.DepartAsync();

        var seen = await HotelStatusesAsync(stay);
        Assert.Equal(ServiceStatus.Cancelled, seen[requests[ServiceStatus.Pending]]);
        Assert.Equal(ServiceStatus.Cancelled, seen[requests[ServiceStatus.Accepted]]);
        Assert.Equal(ServiceStatus.Cancelled, seen[requests[ServiceStatus.InProgress]]);
        Assert.Equal(ServiceStatus.Done, seen[requests[ServiceStatus.Done]]);
        Assert.Equal(ServiceStatus.Declined, seen[requests[ServiceStatus.Declined]]);
        Assert.Single(_api.Notifier.For(requests[ServiceStatus.Accepted]), s => s.Change == RequestChange.Cancelled);
    }

    [Fact]
    public async Task La_prolongation_rouvre_le_sejour_jusqu_a_la_nouvelle_heure()
    {
        var stay = new StayScenario(_api);
        await DeparturePassedAsync(stay, Departure);
        Assert.Equal("STAY_NOT_IN_HOUSE", await (await stay.SubmitAsync()).ProblemCodeAsync());

        Assert.Equal(MessageOutcome.Processed, await ExtendAsync(stay, Departure.AddDays(1)));

        await stay.SubmittedAsync();
        Assert.Equal(HttpStatusCode.OK, (await stay.Guest.GetAsync($"{stay.GuestRoute()}/menu")).StatusCode);

        await using var db = database.NewContext();
        var stored = await db.Stays.AsNoTracking().SingleAsync(s => s.ReservationId == stay.ReservationId);
        Assert.Equal(Departure.AddDays(1), stored.DepartureAt);
        Assert.Equal(DateOnly.FromDateTime(Departure.AddDays(1).UtcDateTime), stored.CheckOut);

        // Puis la nouvelle heure passe à son tour : le séjour se referme.
        await DeparturePassedAsync(stay, Departure.AddDays(1));
        Assert.Equal("STAY_NOT_IN_HOUSE", await (await stay.SubmitAsync()).ProblemCodeAsync());
    }

    [Fact]
    public async Task Une_heure_passee_plus_ancienne_que_la_prolongation_livree_en_retard_est_ignoree()
    {
        var stay = new StayScenario(_api);
        await ExtendAsync(stay, Departure.AddHours(4));      // départ tardif : 14 h
        var open = await stay.SubmittedAsync();

        // Renvoi tardif de l'heure passée de 10 h : il ne ferme rien.
        Assert.Equal(MessageOutcome.Processed, await DeparturePassedAsync(stay, Departure));

        await stay.SubmittedAsync();
        Assert.Equal(ServiceStatus.Pending, (await HotelStatusesAsync(stay))[open.PublicId]);
        Assert.DoesNotContain(_api.Notifier.For(open.PublicId), s => s.Change == RequestChange.Cancelled);
    }

    [Fact]
    public async Task Une_prolongation_plus_ancienne_livree_apres_l_heure_passee_ne_rouvre_rien()
    {
        var stay = new StayScenario(_api);
        await ExtendAsync(stay, Departure.AddDays(1));
        await DeparturePassedAsync(stay, Departure.AddDays(1));

        // Renvoi tardif d'une prolongation antérieure (autre message, heure plus tôt).
        await ExtendAsync(stay, Departure.AddHours(2));

        Assert.Equal("STAY_NOT_IN_HOUSE", await (await stay.SubmitAsync()).ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_depart_enregistre_n_est_jamais_rouvert_par_une_prolongation()
    {
        var stay = new StayScenario(_api);
        await stay.DepartAsync();

        Assert.Equal(MessageOutcome.Processed, await ExtendAsync(stay, Departure.AddDays(3)));

        Assert.Equal("STAY_NOT_IN_HOUSE", await (await stay.SubmitAsync()).ProblemCodeAsync());
        // L'avis, lui, reste possible.
        Assert.Equal(HttpStatusCode.OK, (await stay.Guest.PutAsJsonAsync($"{stay.GuestRoute()}/feedback", new { rating = 4 })).StatusCode);
    }

    [Fact]
    public async Task Les_messages_rejoues_ne_font_rien_de_plus()
    {
        var stay = new StayScenario(_api);
        var passed = Guid.NewGuid();
        var extended = Guid.NewGuid();

        await DeparturePassedAsync(stay, Departure, passed);
        await ExtendAsync(stay, Departure.AddDays(1), extended);
        var request = await stay.SubmittedAsync();

        // Même identifiants : déjà traités, le séjour reste ouvert et la demande aussi.
        Assert.Equal(MessageOutcome.Duplicate, await DeparturePassedAsync(stay, Departure, passed));
        Assert.Equal(MessageOutcome.Duplicate, await ExtendAsync(stay, Departure.AddDays(1), extended));

        Assert.Equal(ServiceStatus.Pending, (await HotelStatusesAsync(stay))[request.PublicId]);
        await stay.SubmittedAsync();
    }

    [Fact]
    public async Task Une_heure_passee_pour_une_reservation_inconnue_ne_casse_rien_et_l_arrivee_tardive_ne_rouvre_pas()
    {
        var neighbour = new StayScenario(_api);
        var request = await neighbour.SubmittedAsync();
        var unknown = new StayScenario(_api, StayPresence.NotArrived);

        Assert.Equal(MessageOutcome.Processed, await DeparturePassedAsync(unknown, Departure));

        // Ni avis (jamais arrivé), ni demande ; le voisin n'a rien perdu.
        Assert.Equal("STAY_NOT_STARTED", await (await unknown.Guest.PutAsJsonAsync($"{unknown.GuestRoute()}/feedback", new { rating = 4 })).ProblemCodeAsync());
        Assert.Equal("STAY_NOT_IN_HOUSE", await (await unknown.SubmitAsync()).ProblemCodeAsync());
        Assert.Equal(ServiceStatus.Pending, (await HotelStatusesAsync(neighbour))[request.PublicId]);

        // L'arrivée livrée en retard ne rouvre pas un séjour dont l'heure est passée.
        await unknown.ArriveAsync();
        Assert.Equal("STAY_NOT_IN_HOUSE", await (await unknown.SubmitAsync()).ProblemCodeAsync());
    }

    [Fact]
    public async Task Une_prolongation_pour_une_reservation_inconnue_n_ouvre_rien_avant_l_arrivee()
    {
        var unknown = new StayScenario(_api, StayPresence.NotArrived);

        Assert.Equal(MessageOutcome.Processed, await ExtendAsync(unknown, Departure.AddDays(1)));
        Assert.Equal("STAY_NOT_IN_HOUSE", await (await unknown.SubmitAsync()).ProblemCodeAsync());

        // Arrivée, puis renvoi tardif d'une heure passée plus ancienne : le séjour reste ouvert.
        await unknown.ArriveAsync();
        await DeparturePassedAsync(unknown, Departure);
        await unknown.SubmittedAsync();
    }

    [Fact]
    public async Task Un_message_qui_change_l_hotel_d_une_reservation_part_en_file_d_erreur_sans_rien_annuler()
    {
        var stay = new StayScenario(_api);
        var request = await stay.SubmittedAsync();

        await Assert.ThrowsAsync<InvalidMessageException>(() => DeparturePassedAsync(stay, Departure, hotel: Guid.NewGuid()));

        Assert.Equal(ServiceStatus.Pending, (await HotelStatusesAsync(stay))[request.PublicId]);
        await stay.SubmittedAsync();
    }

    [Fact]
    public async Task La_fin_d_un_sejour_n_annule_pas_les_demandes_d_un_autre_ni_ne_rouvre_un_sejour_a_un_autre_voyageur()
    {
        var awa = new StayScenario(_api);
        var other = new StayScenario(_api);
        var otherRequest = await other.SubmittedAsync();

        await DeparturePassedAsync(awa, Departure);
        await ExtendAsync(awa, Departure.AddDays(1));

        // La demande de l'autre séjour n'a pas bougé.
        Assert.Equal(ServiceStatus.Pending, (await HotelStatusesAsync(other))[otherRequest.PublicId]);

        // Séjour rouvert, mais seulement pour Awa : un autre voyageur, avec la
        // référence d'Awa, reçoit la même réponse qu'un séjour pas commencé.
        var intruder = _api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));
        Assert.Equal("STAY_NOT_IN_HOUSE", await (await awa.SubmitAsync(by: intruder)).ProblemCodeAsync());
        Assert.Equal("STAY_NOT_IN_HOUSE", await (await intruder.GetAsync($"{awa.GuestRoute()}/menu")).ProblemCodeAsync());
    }

    public static TheoryData<string, object> Forged => new()
    {
        { "référence hors format", TestMessages.DeparturePassed(Guid.NewGuid(), "../admin", Guid.NewGuid(), Guid.NewGuid(), Departure) },
        { "hôtel vide", TestMessages.DeparturePassed(Guid.NewGuid(), "ATOO-FIN-SANS-HOTEL", Guid.Empty, Guid.NewGuid(), Departure) },
        { "réservation vide", TestMessages.DeparturePassed(Guid.Empty, "ATOO-FIN-SANS-RESA", Guid.NewGuid(), Guid.NewGuid(), Departure) },
    };

    [Theory]
    [MemberData(nameof(Forged))]
    public async Task Un_message_d_heure_passee_incoherent_part_en_file_d_erreur(string why, object data)
    {
        Assert.NotNull(why);
        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("stay.departure_passed", data));
    }

    [Fact]
    public async Task Une_heure_de_depart_absente_ou_une_version_inconnue_part_en_file_d_erreur()
    {
        var stay = new StayScenario(_api);
        var withoutDeparture = TestMessages.DeparturePassed(stay.ReservationId, stay.Reference, stay.HotelId, stay.GuestId, Departure);
        withoutDeparture.Remove("departureAt");
        var extendedWithoutDeparture = TestMessages.Extended(stay.ReservationId, stay.Reference, stay.HotelId, stay.GuestId, Departure);
        extendedWithoutDeparture.Remove("departureAt");

        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("stay.departure_passed", withoutDeparture));
        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("stay.extended", extendedWithoutDeparture));
        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("stay.departure_passed",
            TestMessages.DeparturePassed(stay.ReservationId, stay.Reference, stay.HotelId, stay.GuestId, Departure), version: 2));

        // Aucun n'a fermé le séjour.
        await stay.SubmittedAsync();
    }
}
