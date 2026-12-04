using System.Security.Claims;
using Atoo.StayServices.Api.Realtime;
using Atoo.StayServices.Api.Security;

namespace Atoo.StayServices.Tests.Realtime;

/// <summary>
/// Qui entre dans quel groupe du canal temps réel. Un groupe donne accès à
/// des demandes : chacun ne rejoint que les siens. Pour un employé, l'hôtel
/// est celui dont la politique a VÉRIFIÉ les droits (voir StayServicesHubTests).
/// </summary>
public sealed class HubGroupsTests
{
    private static readonly Guid Subject = Guid.NewGuid();
    private static readonly Guid Hotel = Guid.NewGuid();

    private static ClaimsPrincipal User(string kind, string? subject = null) => new(new ClaimsIdentity(
        [new Claim(AtooClaims.Subject, subject ?? Subject.ToString()), new Claim(AtooClaims.Kind, kind)],
        authenticationType: "test"));

    [Fact]
    public void Un_voyageur_ne_rejoint_que_son_propre_groupe()
    {
        Assert.Equal([HubGroups.Guest(Subject)], HubGroups.For(User(CallerKinds.Guest), verifiedHotel: null));
    }

    [Fact]
    public void Un_voyageur_ne_rejoint_jamais_un_groupe_d_hotel()
    {
        // Même si un hôtel vérifié traînait dans la requête.
        Assert.Equal([HubGroups.Guest(Subject)], HubGroups.For(User(CallerKinds.Guest), Hotel));
    }

    [Fact]
    public void Un_employe_recoit_les_demandes_de_l_hotel_verifie()
    {
        Assert.Equal([HubGroups.HotelRequests(Hotel)], HubGroups.For(User(CallerKinds.Staff), Hotel));
    }

    [Fact]
    public void Un_employe_sans_hotel_verifie_ne_recoit_rien()
    {
        Assert.Empty(HubGroups.For(User(CallerKinds.Staff), verifiedHotel: null));
    }

    [Fact]
    public void Sans_sujet_UUID_ou_sans_nature_connue_aucun_groupe()
    {
        Assert.Empty(HubGroups.For(User(CallerKinds.Guest, subject: "42"), verifiedHotel: null));
        Assert.Empty(HubGroups.For(User("SERVICE"), Hotel));
    }
}
