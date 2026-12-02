using Atoo.StayServices.Api.Application;
using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Endpoints;
using Atoo.StayServices.Api.Persistence;
using Atoo.StayServices.Api.Stays;
using Atoo.StayServices.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Atoo.StayServices.Tests.Application;

/// <summary>
/// Deux avis envoyés au même instant (deux téléphones, double appui). Un
/// test HTTP en parallèle ne provoque la collision que par hasard : ici, on
/// la FORCE, en glissant l'avis concurrent juste avant notre enregistrement.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class FeedbackRaceTests(PostgresFixture database)
{
    /// <summary>Au premier enregistrement, un « autre téléphone » crée l'avis du même séjour.</summary>
    private sealed class CompetingFeedback(PostgresFixture database, StayContext stay) : SaveChangesInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_done)
            {
                _done = true;
                await using var other = database.NewContext();
                other.StayFeedbacks.Add(StayFeedback.Create(stay, Guid.NewGuid(), 1, "L'autre téléphone", DateTimeOffset.UtcNow));
                await other.SaveChangesAsync(cancellationToken);
            }
            return result;
        }
    }

    [Fact]
    public async Task L_envoi_qui_bute_sur_l_avis_concurrent_est_rejoue_en_mise_a_jour()
    {
        var guestId = Guid.NewGuid();
        var stay = new StayContext($"ATOO-{Guid.NewGuid():N}"[..20], Guid.NewGuid(), "Awa Traoré", "204", StayPresence.InHouse);
        var stays = new FakeStays();
        stays.Add(guestId, stay);

        var options = new DbContextOptionsBuilder<StayServicesDbContext>();
        DatabaseSetup.Configure(options, database.ConnectionString);
        options.AddInterceptors(new CompetingFeedback(database, stay));
        await using var db = new StayServicesDbContext(options.Options);
        using var metrics = new TestMetrics();
        var service = new FeedbackService(db, stays, TimeProvider.System, metrics.Metrics);

        var saved = await service.RateAsync(guestId, stay.Reference, TestTokens.Client(guestId.ToString()),
            new RateStayBody(5, "Parfait"), CancellationToken.None);

        // Pas d'erreur pour le voyageur, un seul avis, et c'est le sien (le dernier arrivé).
        Assert.Equal(5, saved.Rating);
        await using var check = database.NewContext();
        var stored = await check.StayFeedbacks.SingleAsync(f => f.ReservationReference == StayReference.Key(stay.Reference));
        Assert.Equal(5, stored.Rating);
        Assert.Equal("Parfait", stored.Comment);
    }
}
