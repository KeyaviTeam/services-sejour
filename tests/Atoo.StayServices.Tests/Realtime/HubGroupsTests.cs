using System.Security.Claims;
using Atoo.StayServices.Api.Realtime;
using Atoo.StayServices.Api.Security;
using Atoo.StayServices.Tests.Support;

namespace Atoo.StayServices.Tests.Realtime;

/// <summary>
/// Qui entre dans quel groupe du canal temps réel. Un groupe donne accès à
/// des demandes : chacun ne rejoint que les siens, d'après son jeton.
/// </summary>
public sealed class HubGroupsTests
{
    private static readonly Guid Subject = Guid.NewGuid();
    private static readonly Guid Hotel = Guid.Parse(TestTokens.HotelPublicId);

    private static ClaimsPrincipal User(string principalType, params Claim[] more) => new(new ClaimsIdentity(
        [new Claim(AtooClaims.Subject, Subject.ToString()), new Claim(AtooClaims.PrincipalType, principalType), .. more],
        authenticationType: "test"));

    private static Claim Permission(string permission) => new(AtooClaims.Permissions, permission);

    private static readonly Claim AtHotel = new(AtooClaims.EstablishmentPublicId, TestTokens.HotelPublicId);

    [Fact]
    public void Un_voyageur_ne_rejoint_que_son_propre_groupe()
    {
        Assert.Equal([HubGroups.Guest(Subject)], HubGroups.For(User(PrincipalTypes.Client)));
    }

    [Fact]
    public void Un_employe_qui_traite_les_demandes_recoit_celles_de_SON_hotel()
    {
        var groups = HubGroups.For(User(PrincipalTypes.Employee, AtHotel, Permission(AtooPermissions.StayRequests)));

        Assert.Equal([HubGroups.HotelRequests(Hotel)], groups);
    }

    [Fact]
    public void Le_proprietaire_recoit_les_demandes_de_son_hotel()
    {
        var groups = HubGroups.For(User(PrincipalTypes.Employee, AtHotel, new Claim(AtooClaims.IsOwner, "true")));

        Assert.Equal([HubGroups.HotelRequests(Hotel)], groups);
    }

    [Fact]
    public void Sans_la_permission_un_employe_ne_recoit_rien()
    {
        Assert.Empty(HubGroups.For(User(PrincipalTypes.Employee, AtHotel, Permission("calls.answer"))));
    }

    [Fact]
    public void Un_agent_ATOO_ne_recoit_rien_ici()
    {
        Assert.Empty(HubGroups.For(User(PrincipalTypes.Backoffice, Permission(AtooPermissions.StayRequests))));
    }

    [Fact]
    public void Sans_sujet_UUID_ou_sans_type_connu_aucun_groupe()
    {
        var withoutUuid = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(AtooClaims.Subject, "42"), new Claim(AtooClaims.PrincipalType, PrincipalTypes.Client)], "test"));

        Assert.Empty(HubGroups.For(withoutUuid));
        Assert.Empty(HubGroups.For(User("ROBOT")));
        // Employé sans hôtel : il n'a rien à recevoir.
        Assert.Empty(HubGroups.For(User(PrincipalTypes.Employee, Permission(AtooPermissions.StayRequests))));
    }
}
