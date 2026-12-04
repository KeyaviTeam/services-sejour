using System.Net;
using Atoo.StayServices.Api.Messaging;
using Atoo.StayServices.Tests.Support;

namespace Atoo.StayServices.Tests.Endpoints;

/// <summary>
/// Les droits du personnel arrivent par le message <c>staff.access.updated</c>
/// (exchange <c>atoo.catalogue</c>, file <c>sejour.catalogue-events</c>) :
/// traités une seule fois, et un message incohérent est refusé net.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class StaffAccessMessageTests(PostgresFixture database)
{
    private static async Task<HttpStatusCode> HotelListAsync(StayApi api, Guid hotel, Guid person)
    {
        using var staff = api.ClientFor(TestTokens.Employee(hotelPublicId: null, subject: person.ToString()));
        staff.DefaultRequestHeaders.Add("X-Establishment-Id", hotel.ToString());
        return (await staff.GetAsync($"{StayScenario.Prefix}/hotel/requests")).StatusCode;
    }

    [Fact]
    public async Task Les_droits_recus_par_message_ouvrent_les_demandes_de_l_hotel()
    {
        using var api = new StayApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());

        var outcome = await api.PublishAsync("staff.access.updated", TestMessages.StaffAccess(hotel, person, ["stay.requests"]));

        Assert.Equal(MessageOutcome.Processed, outcome);
        Assert.Equal(HttpStatusCode.OK, await HotelListAsync(api, hotel, person));
    }

    [Fact]
    public async Task Le_meme_message_livre_deux_fois_n_est_traite_qu_une_fois()
    {
        using var api = new StayApi(database);
        var messageId = Guid.NewGuid();
        var data = TestMessages.StaffAccess(Guid.NewGuid(), Guid.NewGuid(), ["stay.requests"]);

        Assert.Equal(MessageOutcome.Processed, await api.PublishAsync("staff.access.updated", data, messageId));
        Assert.Equal(MessageOutcome.Duplicate, await api.PublishAsync("staff.access.updated", data, messageId));
    }

    [Fact]
    public async Task Un_retrait_recu_par_message_ferme_la_porte()
    {
        using var api = new StayApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.PublishAsync("staff.access.updated", TestMessages.StaffAccess(hotel, person, ["stay.requests"], revision: 1));

        await api.PublishAsync("staff.access.updated", TestMessages.StaffAccess(hotel, person, [], revoked: true, revision: 2));

        Assert.Equal(HttpStatusCode.Forbidden, await HotelListAsync(api, hotel, person));
    }

    [Fact]
    public async Task Un_message_de_droits_incoherent_part_en_file_d_erreur()
    {
        using var api = new StayApi(database);

        await Assert.ThrowsAsync<InvalidMessageException>(() => api.PublishAsync("staff.access.updated",
            TestMessages.StaffAccess(Guid.NewGuid(), Guid.NewGuid(), ["stay.requests"], revision: -1)));
        await Assert.ThrowsAsync<InvalidMessageException>(() => api.PublishAsync("staff.access.updated",
            TestMessages.StaffAccess(Guid.Empty, Guid.NewGuid(), ["stay.requests"])));
        // Champ du contrat absent : tous les champs sont toujours envoyés.
        await Assert.ThrowsAsync<InvalidMessageException>(() => api.PublishAsync("staff.access.updated",
            new { establishmentId = Guid.NewGuid(), subject = Guid.NewGuid(), owner = false, revoked = false, revision = 1 }));
    }

    [Fact]
    public async Task Une_version_inconnue_est_refusee_plutot_que_mal_lue()
    {
        using var api = new StayApi(database);

        await Assert.ThrowsAsync<InvalidMessageException>(() => api.PublishAsync("staff.access.updated",
            TestMessages.StaffAccess(Guid.NewGuid(), Guid.NewGuid(), ["stay.requests"]), version: 2));
    }

    [Fact]
    public async Task Un_type_que_le_service_ne_traite_pas_est_confirme_sans_rien_faire()
    {
        using var api = new StayApi(database);

        Assert.Equal(MessageOutcome.Ignored, await api.PublishAsync("establishment.status_changed", new { establishmentId = Guid.NewGuid() }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("pas du json")]
    [InlineData("{\"type\":\"staff.access.updated\"}")]
    [InlineData("[1,2,3]")]
    public async Task Une_enveloppe_illisible_est_refusee(string body)
    {
        using var api = new StayApi(database);

        await Assert.ThrowsAsync<InvalidMessageException>(() => api.PublishAsync(body));
    }
}
