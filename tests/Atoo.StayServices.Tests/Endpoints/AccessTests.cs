using System.Net;
using Atoo.StayServices.Tests.Support;

namespace Atoo.StayServices.Tests.Endpoints;

/// <summary>
/// Chaque route, frappée par chaque type de porteur : seul le bon passe.
/// Aucune base n'est nécessaire : le refus arrive avant tout traitement. Les
/// droits d'un employé sur un hôtel (lus en base) sont testés dans PolicyTests.
/// </summary>
public sealed class AccessTests(StayServicesApiFactory factory) : IClassFixture<StayServicesApiFactory>
{
    private const string Prefix = "/api/v1/stay-services";
    private static readonly string Request = Guid.NewGuid().ToString();

    /// <summary>Routes du voyageur.</summary>
    public static TheoryData<string, string> GuestRoutes => new()
    {
        { "GET", $"{Prefix}/client/stays/ATOO-1/requests" },
        { "POST", $"{Prefix}/client/stays/ATOO-1/requests" },
        { "POST", $"{Prefix}/client/stays/ATOO-1/requests/{Request}/cancel" },
        { "GET", $"{Prefix}/client/stays/ATOO-1/feedback" },
        { "PUT", $"{Prefix}/client/stays/ATOO-1/feedback" },
    };

    /// <summary>Routes de l'hôtel.</summary>
    public static TheoryData<string, string> HotelRoutes => new()
    {
        { "GET", $"{Prefix}/hotel/requests" },
        { "GET", $"{Prefix}/hotel/reservations/ATOO-1" },
        { "POST", $"{Prefix}/hotel/requests/{Request}/accept" },
        { "POST", $"{Prefix}/hotel/requests/{Request}/start" },
        { "POST", $"{Prefix}/hotel/requests/{Request}/done" },
        { "POST", $"{Prefix}/hotel/requests/{Request}/decline" },
        { "PATCH", $"{Prefix}/hotel/requests/{Request}" },
    };

    private async Task<HttpStatusCode> CallAsync(string method, string url, string? token)
    {
        using var client = factory.CreateClient();
        using var message = new HttpRequestMessage(new HttpMethod(method), url)
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
        };
        if (token is not null)
        {
            message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }
        return (await client.SendAsync(message)).StatusCode;
    }

    [Theory]
    [MemberData(nameof(GuestRoutes))]
    [MemberData(nameof(HotelRoutes))]
    public async Task Sans_jeton_rien_ne_passe(string method, string url)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(method, url, token: null));
    }

    [Theory]
    [MemberData(nameof(GuestRoutes))]
    public async Task Les_routes_du_voyageur_sont_fermees_aux_employes(string method, string url)
    {
        Assert.Equal(HttpStatusCode.Forbidden, await CallAsync(method, url, TestTokens.Employee(isOwner: true).Token));
    }

    [Theory]
    [MemberData(nameof(GuestRoutes))]
    [MemberData(nameof(HotelRoutes))]
    public async Task ATOO_et_les_autres_services_n_entrent_nulle_part(string method, string url)
    {
        // Un agent ATOO est reconnu (il tient la carte de départ) mais n'a rien
        // à faire ici : 403. Un compte de service est refusé dès le jeton : 401.
        Assert.Equal(HttpStatusCode.Forbidden, await CallAsync(method, url, TestTokens.AtooAgent()));
        Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(method, url, TestTokens.Service("sejour-service")));
    }

    [Theory]
    [MemberData(nameof(HotelRoutes))]
    public async Task Les_routes_de_l_hotel_sont_fermees_aux_voyageurs_et_sans_hotel_designe(string method, string url)
    {
        Assert.Equal(HttpStatusCode.Forbidden, await CallAsync(method, url, TestTokens.Client()));
        // Jeton d'employé valide, mais aucun hôtel dans l'en-tête : au nom de quel hôtel ?
        Assert.Equal(HttpStatusCode.Forbidden, await CallAsync(method, url, TestTokens.Employee(isOwner: true).Token));
    }
}
