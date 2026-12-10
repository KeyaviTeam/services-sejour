using Atoo.StayServices.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.StayServices.Api.Application;

/// <summary>Le contenu d'un message <c>backoffice.access.updated</c> : l'état complet des droits d'un membre d'ATOO.</summary>
public sealed record BackofficeAccessUpdate(Guid Subject, string Role, IReadOnlyList<string> Permissions, bool Revoked, long Revision);

/// <summary>Tient à jour la copie locale des droits de l'équipe ATOO (carte de départ).</summary>
public sealed partial class BackofficeAccessService(StayServicesDbContext db, TimeProvider clock, ILogger<BackofficeAccessService> logger)
{
    public const int MaxRoleLength = 30;

    /// <summary>Applique l'état s'il est plus récent que celui connu, en une instruction atomique.</summary>
    public async Task<bool> ApplyAsync(BackofficeAccessUpdate update, CancellationToken ct)
    {
        if (update.Subject == Guid.Empty || update.Revision < 0
            || string.IsNullOrWhiteSpace(update.Role) || update.Role.Length > MaxRoleLength
            || update.Permissions.Count > StaffAccessService.MaxPermissions
            || update.Permissions.Any(p => string.IsNullOrWhiteSpace(p) || p.Length > StaffAccessService.MaxPermissionLength))
        {
            throw new ArgumentException("Droits du back-office invalides.", nameof(update));
        }

        var permissions = update.Permissions.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var now = clock.GetUtcNow();
        var written = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO backoffice_access (subject, role, permissions, revoked, revision, updated_at)
            VALUES ({update.Subject}, {update.Role}, {permissions}, {update.Revoked}, {update.Revision}, {now})
            ON CONFLICT (subject) DO UPDATE
               SET role = EXCLUDED.role,
                   permissions = EXCLUDED.permissions,
                   revoked = EXCLUDED.revoked,
                   revision = EXCLUDED.revision,
                   updated_at = EXCLUDED.updated_at
             WHERE backoffice_access.revision < EXCLUDED.revision
            """, ct);
        if (written == 0)
        {
            LogIgnored(logger, update.Subject, update.Revision);
        }
        return written > 0;
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Droits back-office de {Subject} : révision {Revision} ignorée, une plus récente (ou la même) est déjà connue.")]
    private static partial void LogIgnored(ILogger logger, Guid subject, long revision);
}
