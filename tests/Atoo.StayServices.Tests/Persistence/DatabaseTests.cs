using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Stays;
using Atoo.StayServices.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Atoo.StayServices.Tests.Persistence;

/// <summary>
/// Ce que la base GARANTIT elle-même, même si le code applicatif se
/// trompait ou si deux requêtes arrivaient au même instant.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class DatabaseTests(PostgresFixture database)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static StayContext Stay() =>
        new($"ATOO-{Guid.NewGuid():N}"[..20], Guid.NewGuid(), "Awa Traoré", "204", StayPresence.InHouse);

    [Fact]
    public async Task Les_migrations_sont_toutes_appliquees()
    {
        await using var db = database.NewContext();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Deux_avis_pour_le_meme_sejour_sont_refuses_par_la_base()
    {
        var stay = Stay();
        await using (var first = database.NewContext())
        {
            first.StayFeedbacks.Add(StayFeedback.Create(stay, Guid.NewGuid(), 4, null, Now));
            await first.SaveChangesAsync();
        }

        await using var second = database.NewContext();
        second.StayFeedbacks.Add(StayFeedback.Create(stay, Guid.NewGuid(), 2, null, Now));

        await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync());
    }

    [Fact]
    public async Task Une_note_hors_bornes_ou_un_montant_negatif_sont_refuses_par_la_base()
    {
        var stay = Stay();
        await using var db = database.NewContext();
        db.StayFeedbacks.Add(StayFeedback.Create(stay, Guid.NewGuid(), 4, null, Now));
        db.ServiceRequests.Add(ServiceRequest.Submit(stay, Guid.NewGuid(), ServiceCategory.RoomService, "Eau", Now));
        await db.SaveChangesAsync();

        // Écriture directe en SQL : on contourne volontairement le domaine.
        await Assert.ThrowsAnyAsync<Exception>(() =>
            db.Database.ExecuteSqlAsync($"UPDATE stay_feedback SET rating = 9 WHERE reservation_reference = {StayReference.Key(stay.Reference)}"));
        await Assert.ThrowsAnyAsync<Exception>(() =>
            db.Database.ExecuteSqlAsync($"UPDATE service_request SET amount = -1 WHERE reservation_reference = {StayReference.Key(stay.Reference)}"));
    }

    [Fact]
    public async Task Une_modification_sur_une_version_perimee_est_refusee()
    {
        var stay = Stay();
        var request = ServiceRequest.Submit(stay, Guid.NewGuid(), ServiceCategory.RoomService, "Eau", Now);
        await using (var setup = database.NewContext())
        {
            setup.ServiceRequests.Add(request);
            await setup.SaveChangesAsync();
        }

        // Deux réceptionnistes ouvrent la même demande.
        await using var first = database.NewContext();
        await using var second = database.NewContext();
        var seenByFirst = await first.ServiceRequests.SingleAsync(r => r.Id == request.Id);
        var seenBySecond = await second.ServiceRequests.SingleAsync(r => r.Id == request.Id);

        seenByFirst.Accept(Guid.NewGuid(), null, null, null, "Koffi", Now);
        await first.SaveChangesAsync();

        seenBySecond.Decline(Guid.NewGuid(), "Indisponible", Now);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }
}
