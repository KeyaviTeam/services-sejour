using Atoo.StayServices.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.StayServices.Api.Common;

/// <summary>
/// Deux requêtes ont modifié la même demande au même instant : la base a
/// refusé la seconde. On la rejoue sur l'état à jour, et c'est le domaine
/// qui tranche (par exemple « déjà acceptée par un collègue »).
/// </summary>
internal static class ConflictRetry
{
    private const int MaxAttempts = 3;

    public static async Task<T> RunAsync<T>(StayServicesDbContext db, Func<Task<T>> attempt)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                return await attempt();
            }
            catch (DbUpdateConcurrencyException) when (tries < MaxAttempts)
            {
                // Oublier ce qui a été lu : la tentative suivante relit tout.
                db.ChangeTracker.Clear();
            }
        }
    }
}
