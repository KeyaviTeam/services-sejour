using System.Collections.Concurrent;
using Atoo.StayServices.Api.Common;

namespace Atoo.StayServices.Api.Supervision;

/// <summary>
/// Garde chaque lecture quelques secondes : dix personnes sur la page font
/// autant de travail à Prometheus qu'une seule. Un échec est gardé aussi, pour
/// ne pas insister sur un Prometheus arrêté.
/// </summary>
/// <remarks>Clés en nombre fini : elles viennent du code (services et périodes connus), jamais du navigateur.</remarks>
public sealed class HealthCache(TimeProvider clock)
{
    private static readonly TimeSpan FailureLife = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, Slot> _slots = new(StringComparer.Ordinal);

    public async Task<T> GetAsync<T>(string key, TimeSpan life, Func<CancellationToken, Task<T>> read, CancellationToken ct) where T : class
    {
        var slot = _slots.GetOrAdd(key, _ => new Slot());
        await slot.Gate.WaitAsync(ct);
        try
        {
            if (clock.GetUtcNow() >= slot.ExpiresAt)
            {
                try
                {
                    slot.Value = await read(ct);
                    slot.ExpiresAt = clock.GetUtcNow() + life;
                }
                catch (RuleException)
                {
                    slot.Value = null;
                    slot.ExpiresAt = clock.GetUtcNow() + FailureLife;
                }
            }
            return slot.Value as T ?? throw PrometheusClient.Unavailable();
        }
        finally
        {
            slot.Gate.Release();
        }
    }

    private sealed class Slot
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public object? Value { get; set; }
        public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.MinValue;
    }
}
