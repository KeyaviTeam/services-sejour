using System.Security.Claims;
using Atoo.StayServices.Api.Security;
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
/// La connexion passe d'abord par la politique <see cref="AtooPolicies.Realtime"/>
/// (posée sur la route du hub) : jeton Keycloak, puis pour un employé, ses
/// droits sur l'hôtel désigné. À la connexion, chacun rejoint uniquement SES
/// groupes. Rien n'est jamais diffusé à tous.
/// </para>
/// </remarks>
public sealed class StayServicesHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var http = Context.GetHttpContext();
        var groups = HubGroups.For(Context.User!, http is null ? null : CallerIdentity.VerifiedHotelId(http));

        // Ne devrait pas arriver après la politique ; si c'était le cas, rien à recevoir.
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
    /// <param name="verifiedHotel">
    /// L'hôtel dont la politique a vérifié les droits de l'employé ;
    /// <c>null</c> pour un voyageur (ou si rien n'a été vérifié).
    /// </param>
    public static IReadOnlyList<string> For(ClaimsPrincipal user, Guid? verifiedHotel)
    {
        if (CallerIdentity.SubjectId(user) is not { } subject)
        {
            return [];
        }
        return CallerIdentity.Kind(user) switch
        {
            CallerKinds.Guest => [Guest(subject)],
            CallerKinds.Staff when verifiedHotel is { } hotel => [HotelRequests(hotel)],
            _ => [],
        };
    }
}
