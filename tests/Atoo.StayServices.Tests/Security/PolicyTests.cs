using System.Security.Claims;
using Atoo.StayServices.Api.Security;
using Atoo.StayServices.Tests.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Atoo.StayServices.Tests.Security;

/// <summary>
/// Le voyageur et l'hôtel ont chacun leur périmètre, étanche ; ATOO n'a
/// aucun accès ici (ses agents n'ont aucune raison de lire les demandes).
/// </summary>
public sealed class PolicyTests(StayServicesApiFactory factory) : IClassFixture<StayServicesApiFactory>
{
    private async Task<bool> Allows(string policy, params Claim[] claims)
    {
        var authorization = factory.Services.GetRequiredService<IAuthorizationService>();
        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "test"));
        return (await authorization.AuthorizeAsync(user, resource: null, policy)).Succeeded;
    }

    private static Claim Type(string principalType) => new(AtooClaims.PrincipalType, principalType);

    private static readonly Claim Hotel = new(AtooClaims.EstablishmentPublicId, TestTokens.HotelPublicId);

    private static Claim Permission(string permission) => new(AtooClaims.Permissions, permission);

    [Fact]
    public async Task Traiter_les_demandes_exige_un_hotel_ET_la_permission_stay_requests()
    {
        Assert.True(await Allows(AtooPolicies.StayRequests,
            Type(PrincipalTypes.Employee), Hotel, Permission(AtooPermissions.StayRequests)));

        // Sans la permission (une femme de chambre qui ne fait que décrocher, par exemple).
        Assert.False(await Allows(AtooPolicies.StayRequests,
            Type(PrincipalTypes.Employee), Hotel, Permission("calls.answer")));

        // Sans hôtel (compte tout juste inscrit) : au nom de quel hôtel ?
        Assert.False(await Allows(AtooPolicies.StayRequests,
            Type(PrincipalTypes.Employee), Permission(AtooPermissions.StayRequests)));
    }

    [Fact]
    public async Task Le_proprietaire_a_la_permission_sans_qu_elle_soit_ecrite()
    {
        var owner = new Claim(AtooClaims.IsOwner, "true");
        Assert.True(await Allows(AtooPolicies.StayRequests, Type(PrincipalTypes.Employee), Hotel, owner));
    }

    [Fact]
    public async Task Un_identifiant_d_hotel_qui_n_est_pas_un_UUID_est_refuse()
    {
        // Ancien identifiant numérique interne : jamais accepté comme hôtel.
        Assert.False(await Allows(AtooPolicies.StayRequests,
            Type(PrincipalTypes.Employee), new Claim(AtooClaims.EstablishmentPublicId, "7"), Permission(AtooPermissions.StayRequests)));
    }

    [Fact]
    public async Task Un_voyageur_n_entre_que_dans_le_perimetre_voyageur()
    {
        Assert.True(await Allows(AtooPolicies.Client, Type(PrincipalTypes.Client)));
        // Même avec des claims d'employé ajoutés à la main : c'est le type qui compte.
        Assert.False(await Allows(AtooPolicies.StayRequests,
            Type(PrincipalTypes.Client), Hotel, Permission(AtooPermissions.StayRequests)));
    }

    [Fact]
    public async Task Un_employe_n_entre_pas_dans_le_perimetre_voyageur()
    {
        Assert.False(await Allows(AtooPolicies.Client, Type(PrincipalTypes.Employee), Hotel));
    }

    [Fact]
    public async Task Un_agent_ATOO_n_a_acces_a_rien_ici()
    {
        Assert.False(await Allows(AtooPolicies.StayRequests,
            Type(PrincipalTypes.Backoffice), Hotel, Permission(AtooPermissions.StayRequests)));
        Assert.False(await Allows(AtooPolicies.Client, Type(PrincipalTypes.Backoffice)));
    }
}
