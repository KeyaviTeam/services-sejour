using System.Diagnostics.Metrics;
using Atoo.StayServices.Api.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;

namespace Atoo.StayServices.Tests.Support;

/// <summary>Des métriques isolées pour un test, et de quoi lire ce qu'elles ont compté.</summary>
public sealed class TestMetrics : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();

    public TestMetrics() => Metrics = new StayServicesMetrics(Meters);

    public IMeterFactory Meters => _services.GetRequiredService<IMeterFactory>();

    public StayServicesMetrics Metrics { get; }

    /// <summary>Écoute un compteur de <see cref="StayServicesMetrics"/> (par exemple <c>atoo.stay_requests.created</c>).</summary>
    public static MetricCollector<long> Collect(IServiceProvider services, string instrument) =>
        new(services.GetRequiredService<IMeterFactory>(), StayServicesMetrics.MeterName, instrument);

    public MetricCollector<long> Collect(string instrument) => Collect(_services, instrument);

    public void Dispose() => _services.Dispose();
}
