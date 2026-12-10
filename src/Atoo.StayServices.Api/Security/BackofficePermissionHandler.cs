using Atoo.StayServices.Api.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Atoo.StayServices.Api.Security;

/// <summary>Exigence : un membre de l'équipe ATOO avec cette permission du back-office.</summary>
public sealed record BackofficePermissionRequirement(string Permission) : IAuthorizationRequirement;

/// <summary>
/// Vérifie la permission d'un membre d'ATOO dans la copie locale de ses
/// droits (<c>backoffice_access</c>, message <c>backoffice.access.updated</c>).
/// Fermé par défaut : pas de ligne, ligne retirée ou permission absente, refus.
/// </summary>
public sealed class BackofficePermissionHandler(StayServicesDbContext db, IHttpContextAccessor accessor)
    : AuthorizationHandler<BackofficePermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, BackofficePermissionRequirement requirement)
    {
        var http = accessor.HttpContext;
        if (http is null || CallerIdentity.Kind(context.User) != CallerKinds.Backoffice || CallerIdentity.SubjectId(context.User) is not { } subject)
        {
            return;
        }

        var access = await db.BackofficeAccess.AsNoTracking().SingleOrDefaultAsync(a => a.Subject == subject, http.RequestAborted);
        if (access is null || !access.Allows(requirement.Permission))
        {
            ApiErrors.SetRefusal(http, CommonCodes.InsufficientPermission);
            context.Fail(new AuthorizationFailureReason(this, CommonCodes.InsufficientPermission));
            return;
        }
        context.Succeed(requirement);
    }
}
