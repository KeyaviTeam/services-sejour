using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Atoo.StayServices.DevTools;

/// <summary>
/// Un séjour complet, de bout en bout, contre le service LANCÉ en local
/// (http://localhost:5081) : vrais jetons Keycloak, vrais messages RabbitMQ,
/// vraie base. Sert de démonstration et de vérification rapide après un
/// changement.
/// </summary>
/// <remarks>
/// Chaque étape affiche ce qu'elle fait et le statut HTTP reçu ; la première
/// qui ne donne pas le résultat attendu arrête tout, avec un message clair.
/// </remarks>
internal static class DevDemo
{
    private const string Service = "http://localhost:5081";
    private const string Prefix = Service + "/api/v1/stay-services";

    /// <summary>Le temps qu'un message d'Hébergement soit traité (le premier après un démarrage est le plus lent).</summary>
    private static readonly TimeSpan MessageDelay = TimeSpan.FromSeconds(15);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task<int> RunAsync(IReadOnlyDictionary<string, string> env)
    {
        if (!await IsUpAsync())
        {
            Console.WriteLine($"Le service ne répond pas sur {Service}. Lancez-le d'abord : dotnet run --project src/Atoo.StayServices.Api");
            return 1;
        }

        var guestPerson = DevData.FindPerson("voyageur")!;
        var receptionPerson = DevData.FindPerson("receptionniste")!;
        await DevDatabase.GrantAsync(receptionPerson, env, revoke: false);
        var guest = await DevKeycloak.TokenAsync(guestPerson, env);
        var reception = await DevKeycloak.TokenAsync(receptionPerson, env);
        var guestId = await DevKeycloak.SubjectAsync(guestPerson, env);

        var reference = DevMessages.NewReference();
        var stay = $"{Prefix}/client/stays/{reference}";
        Step($"Séjour {reference}, chambre 204, hôtel {DevData.HotelId}");

        var early = await SendAsync(HttpMethod.Post, $"{stay}/requests", guest, new { category = "ROOM_SERVICE", message = "Deux bouteilles d'eau" });
        Expect("Demande avant l'arrivée : refusée", early, HttpStatusCode.Conflict);

        await DevMessages.CheckInAsync(reference, guestId, "204", guestName: null, env);
        Step("Arrivée publiée (stay.checked_in)");

        var created = await UntilAsync(
            () => SendAsync(HttpMethod.Post, $"{stay}/requests", guest, new { category = "ROOM_SERVICE", message = "Deux bouteilles d'eau" }),
            HttpStatusCode.Created);
        Expect("Le voyageur demande deux bouteilles d'eau", created, HttpStatusCode.Created);
        var requestId = created.Body.GetProperty("publicId").GetGuid();

        var list = await SendAsync(HttpMethod.Get, $"{Prefix}/hotel/requests", reception);
        Expect("La réception voit la demande", list, HttpStatusCode.OK);
        var seen = list.Body.EnumerateArray().Single(r => r.GetProperty("publicId").GetGuid() == requestId);
        Console.WriteLine($"     chambre {seen.GetProperty("roomCodes")}, nom {(seen.GetProperty("guestName").ValueKind == JsonValueKind.Null ? "(non envoyé par Hébergement)" : seen.GetProperty("guestName").ToString())}");

        var hotelRequest = $"{Prefix}/hotel/requests/{requestId}";
        Expect("La réception accepte (500 FCFA, 10 min)",
            await SendAsync(HttpMethod.Post, $"{hotelRequest}/accept", reception, new { note = "On arrive", amount = 500, delayMinutes = 10 }), HttpStatusCode.OK);
        Expect("La réception commence", await SendAsync(HttpMethod.Post, $"{hotelRequest}/start", reception), HttpStatusCode.OK);
        Expect("La réception termine", await SendAsync(HttpMethod.Post, $"{hotelRequest}/done", reception), HttpStatusCode.OK);

        await DevMessages.CheckOutAsync(reference, guestId, env);
        Step("Départ publié (stay.checked_out)");
        var late = await UntilAsync(
            () => SendAsync(HttpMethod.Post, $"{stay}/requests", guest, new { category = "ROOM_SERVICE", message = "Encore de l'eau" }),
            HttpStatusCode.Conflict);
        Expect("Demande après le départ : refusée", late, HttpStatusCode.Conflict);

        Expect("Le voyageur note son séjour (5/5)",
            await SendAsync(HttpMethod.Put, $"{stay}/feedback", guest, new { rating = 5, comment = "Service rapide" }), HttpStatusCode.OK);
        var file = await SendAsync(HttpMethod.Get, $"{Prefix}/hotel/reservations/{reference}", reception);
        Expect("La réception lit la fiche du séjour (demande et avis)", file, HttpStatusCode.OK);

        Console.WriteLine("Démonstration terminée : tout s'est passé comme prévu.");
        return 0;
    }

    private sealed record Reply(HttpStatusCode Status, JsonElement Body, string? Code);

    private sealed class DemoFailed(string message) : Exception(message);

    /// <summary>Un appel au service ; le corps d'une erreur ne sert qu'à lire son <c>code</c>.</summary>
    private static async Task<Reply> SendAsync(HttpMethod method, string url, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (url.StartsWith($"{Prefix}/hotel", StringComparison.Ordinal))
        {
            request.Headers.Add("X-Establishment-Id", DevData.HotelId.ToString());
        }
        using var response = await Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var json = text.Length > 0 ? JsonDocument.Parse(text).RootElement.Clone() : default;
        var code = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("code", out var c) ? c.GetString() : null;
        return new Reply(response.StatusCode, json, code);
    }

    /// <summary>Réessaie tant que le message n'a pas été traité (comme le ferait l'appli : « réessayer »).</summary>
    private static async Task<Reply> UntilAsync(Func<Task<Reply>> call, HttpStatusCode expected)
    {
        var deadline = DateTime.UtcNow + MessageDelay;
        while (true)
        {
            var reply = await call();
            if (reply.Status == expected || DateTime.UtcNow > deadline)
            {
                return reply;
            }
            await Task.Delay(500);
        }
    }

    private static void Step(string text) => Console.WriteLine($"  -  {text}");

    private static void Expect(string text, Reply reply, HttpStatusCode expected)
    {
        var detail = reply.Code is null ? "" : $" {reply.Code}";
        Console.WriteLine($"  {(reply.Status == expected ? "ok" : "!!")} {text} -> {(int)reply.Status}{detail}");
        if (reply.Status != expected)
        {
            throw new DemoFailed($"Attendu {(int)expected}, reçu {(int)reply.Status}{detail}.");
        }
    }

    private static async Task<bool> IsUpAsync()
    {
        try
        {
            return (await Http.GetAsync($"{Service}/health/live")).IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    /// <summary>Pour que Program.cs arrête proprement la démo sur une étape ratée.</summary>
    public static bool IsDemoFailure(Exception error) => error is DemoFailed;
}
