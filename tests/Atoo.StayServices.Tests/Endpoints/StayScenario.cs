using System.Net.Http.Json;
using Atoo.StayServices.Api.Endpoints;
using Atoo.StayServices.Api.Stays;
using Atoo.StayServices.Tests.Support;

namespace Atoo.StayServices.Tests.Endpoints;

/// <summary>
/// Un séjour prêt à l'emploi : un hôtel, un voyageur installé, ses jetons et
/// ceux de la réception. Chaque scénario a ses propres identifiants : les
/// tests partagent la base sans se gêner.
/// </summary>
public sealed class StayScenario
{
    public const string Prefix = "/api/v1/stay-services";

    public StayScenario(StayApi api, StayPresence presence = StayPresence.InHouse)
    {
        Api = api;
        Reference = $"ATOO-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        api.Stays.Add(GuestId, new StayContext(Reference, HotelId, "Awa Traoré", "204", presence));
        Guest = api.ClientFor(TestTokens.Client(GuestId.ToString()));
        Reception = api.ClientFor(TestTokens.Employee(HotelId.ToString(), subject: EmployeeId.ToString()));
    }

    public StayApi Api { get; }
    public Guid HotelId { get; } = Guid.NewGuid();
    public Guid GuestId { get; } = Guid.NewGuid();
    public Guid EmployeeId { get; } = Guid.NewGuid();
    public string Reference { get; }

    /// <summary>Le voyageur, avec son jeton.</summary>
    public HttpClient Guest { get; }

    /// <summary>Un réceptionniste de l'hôtel (permission <c>stay.requests</c>).</summary>
    public HttpClient Reception { get; }

    public string GuestRoute(string? reference = null) => $"{Prefix}/client/stays/{reference ?? Reference}";

    public Task<HttpResponseMessage> SubmitAsync(string category = "ROOM_SERVICE", string message = "Deux bouteilles d'eau", HttpClient? by = null) =>
        (by ?? Guest).PostAsJsonAsync($"{GuestRoute()}/requests", new { category, message });

    /// <summary>Le voyageur demande, et l'on garde la demande créée.</summary>
    public async Task<GuestRequestView> SubmittedAsync(string category = "ROOM_SERVICE", string message = "Deux bouteilles d'eau")
    {
        var response = await SubmitAsync(category, message);
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<GuestRequestView>();
    }

    public Task<HttpResponseMessage> HotelAsync(string action, Guid requestId, object? body = null, HttpClient? by = null) =>
        (by ?? Reception).PostAsJsonAsync($"{Prefix}/hotel/requests/{requestId}/{action}", body ?? new { });

    public async Task<IReadOnlyList<GuestRequestView>> GuestListAsync() =>
        await (await Guest.GetAsync($"{GuestRoute()}/requests")).ReadAsync<List<GuestRequestView>>();

    public async Task<IReadOnlyList<HotelRequestView>> HotelListAsync(HttpClient? by = null) =>
        await (await (by ?? Reception).GetAsync($"{Prefix}/hotel/requests")).ReadAsync<List<HotelRequestView>>();

    /// <summary>Un autre employé du même hôtel, avec les permissions voulues.</summary>
    public HttpClient Colleague(string[]? permissions = null) =>
        Api.ClientFor(TestTokens.Employee(HotelId.ToString(), permissions, subject: Guid.NewGuid().ToString()));
}
