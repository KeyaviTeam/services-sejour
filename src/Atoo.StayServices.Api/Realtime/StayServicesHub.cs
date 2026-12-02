using System.Security.Claims;
using Atoo.StayServices.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Atoo.StayServices.Api.Realtime;

/// <summary>
/// Canal temps réel du service : le voyageur voit sa demande avancer, la
/// réception voit arriver les nouvelles demandes sans recharger.
/// </summary>
/// <remarks>
/// <para>
/// Le canal va dans UN SEUL sens. Le hub n'expose aucune méthode appelable
/// par les applications : toute action passe par l'API HTTP, avec ses
/// contrôles. Il n'y a donc rien à attaquer ici.
/// </para>
/// <para>
/// À la connexion, chacun rejoint uniquement SES groupes, d'après son jeton.
/// Rien n'est jamais diffusé à tous.
/// </para>
/// </remarks>
[Authorize]
public sealed class StayServicesHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var groups = HubGroups.For(Context.User!);

        // Employé sans la permission, agent ATOO : rien à recevoir ici.
        if (groups.Count == 0)
        {
            Context.Abort();
            return;
        }

        foreach (var group in groups)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, group);
        }
        await base.OnConnectedAsync();
    }
}

/// <summary>Noms des groupes SignalR, et qui y entre.</summary>
public static class HubGroups
{
    /// <summary>Un voyageur : ses demandes, sur tous ses appareils.</summary>
    public static string Guest(Guid guestId) => $"guest:{guestId}";

    /// <summary>Les employés d'un hôtel qui traitent les demandes.</summary>
    public static string HotelRequests(Guid hotelId) => $"hotel-requests:{hotelId}";

    /// <summary>Les groupes que ce jeton autorise, et seulement ceux-là.</summary>
    public static IReadOnlyList<string> For(ClaimsPrincipal user)
    {
        if (CallerIdentity.SubjectId(user) is not { } subject)
        {
            return [];
        }
        if (user.HasClaim(AtooClaims.PrincipalType, PrincipalTypes.Client))
        {
            return [Guest(subject)];
        }
        if (CallerIdentity.IsHotelEmployee(user) && CallerIdentity.HasPermission(user, AtooPermissions.StayRequests))
        {
            return [HotelRequests(CallerIdentity.RequireHotelId(user))];
        }
        return [];
    }
}
