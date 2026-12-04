using System.Net;
using System.Net.Http.Json;
using Atoo.StayServices.Api.Messaging;
using Atoo.StayServices.Api.Stays;
using Atoo.StayServices.Tests.Support;

namespace Atoo.StayServices.Tests.Endpoints;

/// <summary>
/// Les séjours arrivent par les messages d'Hébergement <c>stay.checked_in</c>
/// et <c>stay.checked_out</c> (exchange <c>atoo.reservation</c>, file
/// <c>sejour.reservation-events</c>). On vérifie ce qu'ils ouvrent et
/// ferment, l'ordre de livraison, les doublons, et qu'un message faux ne
/// touche à rien (il part en file d'erreur).
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class StayMessageTests(PostgresFixture database) : IDisposable
{
    private readonly StayApi _api = new(database);

    public void Dispose() => _api.Dispose();

    /// <summary>Un séjour dont on écrit soi-même les messages : rien n'est encore arrivé.</summary>
    private StayScenario Empty() => new(_api, StayPresence.NotArrived);

    private Task<MessageOutcome> ArriveAsync(StayScenario stay, string[]? rooms = null, string? guestName = null,
        Guid? guest = null, DateTimeOffset? occurredAt = null, Guid? messageId = null, Guid? hotel = null, string? reference = null) =>
        _api.PublishAsync(TestMessages.Envelope("stay.checked_in",
            TestMessages.CheckedIn(stay.ReservationId, reference ?? stay.Reference, hotel ?? stay.HotelId, guest ?? stay.GuestId, rooms, guestName),
            messageId, occurredAt: occurredAt));

    [Fact]
    public async Task L_arrivee_ouvre_les_demandes_et_la_reception_voit_le_nom_et_les_chambres()
    {
        var stay = Empty();
        Assert.Equal(HttpStatusCode.Conflict, (await stay.SubmitAsync()).StatusCode);

        Assert.Equal(MessageOutcome.Processed, await ArriveAsync(stay, ["101", "102"], guestName: "Awa Traoré"));

        await stay.SubmittedAsync();
        var seen = Assert.Single(await stay.HotelListAsync());
        Assert.Equal("Awa Traoré", seen.GuestName);
        Assert.Equal("101, 102", seen.RoomCodes);
    }

    [Fact]
    public async Task Sans_nom_dans_le_message_la_reception_voit_la_chambre_et_la_reference()
    {
        var stay = Empty();
        await ArriveAsync(stay, ["305"]);

        await stay.SubmittedAsync();
        var seen = Assert.Single(await stay.HotelListAsync());
        Assert.Null(seen.GuestName);
        Assert.Equal("305", seen.RoomCodes);
        Assert.Equal(stay.Reference, seen.ReservationReference);
    }

    [Fact]
    public async Task Un_sejour_sans_compte_n_ouvre_rien_a_personne()
    {
        var stay = Empty();
        await _api.PublishAsync("stay.checked_in", TestMessages.CheckedIn(stay.ReservationId, stay.Reference, stay.HotelId, guest: null));

        var response = await stay.SubmitAsync();

        Assert.Equal("STAY_NOT_IN_HOUSE", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task La_meme_arrivee_livree_deux_fois_n_est_traitee_qu_une_fois()
    {
        var stay = Empty();
        var messageId = Guid.NewGuid();

        Assert.Equal(MessageOutcome.Processed, await ArriveAsync(stay, messageId: messageId));
        Assert.Equal(MessageOutcome.Duplicate, await ArriveAsync(stay, ["999"], messageId: messageId));

        await stay.SubmittedAsync();
        Assert.Equal("204", Assert.Single(await stay.HotelListAsync()).RoomCodes);
    }

    [Fact]
    public async Task Le_depart_ferme_les_demandes_et_ouvre_toujours_l_avis()
    {
        var stay = new StayScenario(_api);
        await stay.DepartAsync();

        Assert.Equal("STAY_NOT_IN_HOUSE", await (await stay.SubmitAsync()).ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.OK, (await stay.Guest.PutAsJsonAsync($"{stay.GuestRoute()}/feedback", new { rating = 4 })).StatusCode);
    }

    [Fact]
    public async Task Un_depart_livre_avant_l_arrivee_n_est_pas_rouvert_par_elle()
    {
        var stay = Empty();

        await stay.DepartAsync();
        await ArriveAsync(stay, occurredAt: DateTimeOffset.UtcNow.AddMinutes(-5));

        // Séjour terminé : pas de demande, mais l'avis reste possible.
        Assert.Equal("STAY_NOT_IN_HOUSE", await (await stay.SubmitAsync()).ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.OK, (await stay.Guest.PutAsJsonAsync($"{stay.GuestRoute()}/feedback", new { rating = 5 })).StatusCode);
    }

    [Fact]
    public async Task Une_arrivee_corrigee_remplace_la_chambre_mais_une_plus_ancienne_livree_en_retard_est_ignoree()
    {
        var stay = Empty();
        var now = DateTimeOffset.UtcNow;

        await ArriveAsync(stay, ["101"], occurredAt: now);
        await ArriveAsync(stay, ["108"], occurredAt: now.AddMinutes(10));   // changement de chambre
        await ArriveAsync(stay, ["101"], occurredAt: now.AddMinutes(5));    // renvoi tardif d'un état périmé

        await stay.SubmittedAsync();
        Assert.Equal("108", Assert.Single(await stay.HotelListAsync()).RoomCodes);
    }

    [Fact]
    public async Task Une_reservation_ne_change_pas_d_hotel_par_message()
    {
        var stay = Empty();
        await ArriveAsync(stay);

        await Assert.ThrowsAsync<InvalidMessageException>(() => ArriveAsync(stay, hotel: Guid.NewGuid()));

        // Rien n'a bougé : les demandes vont toujours au bon hôtel.
        await stay.SubmittedAsync();
        Assert.Single(await stay.HotelListAsync());
    }

    [Fact]
    public async Task Une_reference_deja_prise_par_une_autre_reservation_est_refusee()
    {
        var awa = new StayScenario(_api);
        var other = Empty();

        // Autre réservation, même référence que celle d'Awa, autre voyageur.
        await Assert.ThrowsAsync<InvalidMessageException>(() => ArriveAsync(other, reference: awa.Reference));

        // Le séjour d'Awa n'a pas changé de propriétaire.
        await awa.SubmittedAsync();
    }

    public static TheoryData<string, object> Forged => new()
    {
        { "référence hors format", TestMessages.CheckedIn(Guid.NewGuid(), "../admin", Guid.NewGuid(), Guid.NewGuid()) },
        { "aucune chambre", TestMessages.CheckedIn(Guid.NewGuid(), "ATOO-SANS-CHAMBRE", Guid.NewGuid(), Guid.NewGuid(), rooms: []) },
        { "numéro de chambre vide", TestMessages.CheckedIn(Guid.NewGuid(), "ATOO-CHAMBRE-VIDE", Guid.NewGuid(), Guid.NewGuid(), rooms: ["  "]) },
        { "numéro de chambre trop long", TestMessages.CheckedIn(Guid.NewGuid(), "ATOO-CHAMBRE-LONGUE", Guid.NewGuid(), Guid.NewGuid(), rooms: [new string('9', 21)]) },
        { "hôtel vide", TestMessages.CheckedIn(Guid.NewGuid(), "ATOO-SANS-HOTEL", Guid.Empty, Guid.NewGuid()) },
        { "réservation vide", TestMessages.CheckedIn(Guid.Empty, "ATOO-SANS-RESA", Guid.NewGuid(), Guid.NewGuid()) },
    };

    [Theory]
    [MemberData(nameof(Forged))]
    public async Task Un_message_d_arrivee_incoherent_part_en_file_d_erreur(string why, object data)
    {
        Assert.NotNull(why);
        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("stay.checked_in", data));
    }

    [Fact]
    public async Task Un_champ_obligatoire_absent_ou_une_version_inconnue_part_en_file_d_erreur()
    {
        var stay = Empty();
        var withoutCheckOut = TestMessages.CheckedIn(stay.ReservationId, stay.Reference, stay.HotelId, stay.GuestId);
        withoutCheckOut.Remove("checkOut");

        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("stay.checked_in", withoutCheckOut));
        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("stay.checked_in",
            TestMessages.CheckedIn(stay.ReservationId, stay.Reference, stay.HotelId, stay.GuestId), version: 2));

        // Aucun des deux n'a ouvert le séjour.
        Assert.Equal("STAY_NOT_IN_HOUSE", await (await stay.SubmitAsync()).ProblemCodeAsync());
    }
}
