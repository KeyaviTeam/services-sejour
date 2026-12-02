using System.Net.Http.Json;
using Atoo.StayServices.Tests.Endpoints;
using Atoo.StayServices.Tests.Support;

namespace Atoo.StayServices.Tests.Operations;

/// <summary>Les chiffres métier comptent ce qui s'est vraiment passé, et seulement ça.</summary>
[Collection(PostgresTestGroup.Name)]
public sealed class BusinessMetricsTests(PostgresFixture database) : IDisposable
{
    private readonly StayApi _api = new(database);

    public void Dispose() => _api.Dispose();

    private static long Total(Microsoft.Extensions.Diagnostics.Metrics.Testing.MetricCollector<long> collector, string? tag = null, string? value = null) =>
        collector.GetMeasurementSnapshot()
            .Where(m => tag is null || Equals(m.Tags[tag], value))
            .Sum(m => m.Value);

    [Fact]
    public async Task Une_demande_creee_est_comptee_par_rubrique_un_refus_de_saisie_non()
    {
        var stay = new StayScenario(_api);
        using var created = TestMetrics.Collect(_api.Services, "atoo.stay_requests.created");

        await stay.SubmittedAsync("HOUSEKEEPING");
        await stay.SubmitAsync("MESSAGE"); // refusée : rien à compter

        Assert.Equal(1, Total(created));
        Assert.Equal(1, Total(created, "category", "Housekeeping"));
    }

    [Fact]
    public async Task Les_demandes_closes_sont_comptees_par_issue_pas_les_etapes_intermediaires()
    {
        var stay = new StayScenario(_api);
        using var closed = TestMetrics.Collect(_api.Services, "atoo.stay_requests.closed");
        var done = await stay.SubmittedAsync();
        var declined = await stay.SubmittedAsync();
        var cancelled = await stay.SubmittedAsync();

        await stay.HotelAsync("accept", done.PublicId);
        await stay.HotelAsync("start", done.PublicId);
        await stay.HotelAsync("done", done.PublicId);
        await stay.HotelAsync("decline", declined.PublicId, new { note = "Indisponible" });
        await stay.Guest.PostAsync($"{stay.GuestRoute()}/requests/{cancelled.PublicId}/cancel", null);

        Assert.Equal(3, Total(closed));
        Assert.Equal(1, Total(closed, "status", "Done"));
        Assert.Equal(1, Total(closed, "status", "Declined"));
        Assert.Equal(1, Total(closed, "status", "Cancelled"));
    }

    [Fact]
    public async Task Chaque_avis_enregistre_est_compte()
    {
        var stay = new StayScenario(_api);
        using var submitted = TestMetrics.Collect(_api.Services, "atoo.stay_feedback.submitted");

        await stay.Guest.PutAsJsonAsync($"{stay.GuestRoute()}/feedback", new { rating = 4 });
        await stay.Guest.PutAsJsonAsync($"{stay.GuestRoute()}/feedback", new { rating = 9 }); // refusé

        Assert.Equal(1, Total(submitted));
    }
}
