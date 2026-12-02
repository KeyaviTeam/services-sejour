using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;

namespace Atoo.StayServices.DevTools;

/// <summary>
/// Un scénario complet, joué contre le service lancé en local : le voyageur
/// commande, la réception traite, le voyageur suit sa commande puis note
/// son séjour ; on vérifie au passage qu'un intrus ne voit rien. Chaque
/// étape s'affiche.
/// </summary>
/// <remarks>
/// Il passe par l'API publique et le canal temps réel, comme le feront les
/// applications : rien n'est appelé « par derrière ».
/// </remarks>
internal sealed class DemoScenario(string serviceUrl, string secret) : IDisposable
{
    private const string Api = "/api/v1/stay-services";
    private const string Stay = $"{Api}/client/stays/DEMO-SEJOUR";
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(5);

    private readonly List<HttpClient> _clients = [];
    private readonly List<HubConnection> _hubs = [];

    /// <summary>Changements reçus en temps réel, par personne (« CREATED », « ACCEPTED »…).</summary>
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _events = new();

    public static async Task<int> RunAsync(string serviceUrl, string secret)
    {
        using var demo = new DemoScenario(serviceUrl, secret);
        try
        {
            await demo.PlayAsync();
            Console.WriteLine();
            Console.WriteLine("✔ Démonstration réussie : demandes, avis, temps réel et cloisonnement fonctionnent.");
            return 0;
        }
        catch (DemoFailure failure)
        {
            Console.WriteLine($"✘ {failure.Message}");
            return 1;
        }
        catch (HttpRequestException error)
        {
            Console.WriteLine($"✘ Service injoignable sur {serviceUrl} : est-il lancé ? ({error.Message})");
            return 1;
        }
        finally
        {
            await demo.DisconnectAsync();
        }
    }

    private async Task PlayAsync()
    {
        var guest = Client(DevData.Guest);
        var receptionist = Client(DevData.Receptionist);

        Step("1. Awa et la réception ouvrent leur application (canal temps réel)");
        await ConnectAsync(DevData.Guest);
        await ConnectAsync(DevData.Receptionist);
        Done("Connectées.");

        Step("2. Avant son arrivée, Awa ne peut rien commander");
        await ExpectProblemAsync(guest.PostAsJsonAsync($"{Api}/client/stays/DEMO-FUTUR/requests",
            new { category = "ROOM_SERVICE", message = "Un café" }), HttpStatusCode.Conflict, "STAY_NOT_IN_HOUSE");

        Step("3. Arrivée enregistrée : Awa commande en chambre");
        var created = await ReadAsync(await ExpectAsync(guest.PostAsJsonAsync($"{Stay}/requests",
            new { category = "ROOM_SERVICE", message = "Deux bouteilles d'eau et un jus d'orange" }), HttpStatusCode.Created));
        var requestId = created.GetProperty("publicId").GetString()!;
        Done($"Demande {requestId[..8]}… envoyée, statut {created.GetProperty("status").GetString()}.");
        await WaitForEventAsync(DevData.Receptionist, "CREATED");

        Step("4. La réception accepte, annonce 20 minutes et 3 500 FCFA à régler à la livraison");
        await ExpectAsync(receptionist.PostAsJsonAsync($"{Api}/hotel/requests/{requestId}/accept",
            new { note = "Livré dans 20 minutes", amount = 3500, delayMinutes = 20, assignee = "Koffi" }), HttpStatusCode.OK);
        await WaitForEventAsync(DevData.Guest, "ACCEPTED");

        Step("5. En route, puis livré");
        await ExpectAsync(receptionist.PostAsJsonAsync($"{Api}/hotel/requests/{requestId}/start", new { }), HttpStatusCode.OK);
        await WaitForEventAsync(DevData.Guest, "STARTED");
        await ExpectAsync(receptionist.PostAsJsonAsync($"{Api}/hotel/requests/{requestId}/done", new { }), HttpStatusCode.OK);
        await WaitForEventAsync(DevData.Guest, "DONE");
        var mine = await ReadAsync(await ExpectAsync(guest.GetAsync($"{Stay}/requests"), HttpStatusCode.OK));
        var delivered = mine.EnumerateArray().First(r => r.GetProperty("publicId").GetString() == requestId);
        Done($"Awa voit : {delivered.GetProperty("status").GetString()}, {delivered.GetProperty("amount")} {delivered.GetProperty("currency").GetString()}.");

        Step("6. Awa demande du ménage, puis change d'avis avant la prise en charge");
        var housekeeping = await ReadAsync(await ExpectAsync(guest.PostAsJsonAsync($"{Stay}/requests",
            new { category = "HOUSEKEEPING", message = "Des serviettes propres" }), HttpStatusCode.Created));
        await ExpectAsync(guest.PostAsync($"{Stay}/requests/{housekeeping.GetProperty("publicId").GetString()}/cancel", null), HttpStatusCode.OK);
        Done("Demande annulée.");

        Step("7. Awa note son séjour, la réception le lit dans la fiche de la réservation");
        await ExpectAsync(guest.PutAsJsonAsync($"{Stay}/feedback", new { rating = 5, comment = "Accueil parfait" }), HttpStatusCode.OK);
        var file = await ReadAsync(await ExpectAsync(receptionist.GetAsync($"{Api}/hotel/reservations/DEMO-SEJOUR"), HttpStatusCode.OK));
        Done($"Fiche : {file.GetProperty("requests").GetArrayLength()} demande(s), note {file.GetProperty("feedback").GetProperty("rating")}/5.");

        Step("8. Cloisonnement");
        await ExpectProblemAsync(guest.GetAsync($"{Api}/client/stays/DEMO-AUTRE/feedback"), HttpStatusCode.NoContent, code: null);
        await ExpectProblemAsync(guest.PostAsJsonAsync($"{Api}/client/stays/DEMO-AUTRE/requests",
            new { category = "ASSISTANCE", message = "Test" }), HttpStatusCode.NotFound, "STAY_NOT_FOUND");
        Done("Awa ne voit ni ne touche la réservation de Jean.");
        await ExpectAsync(Client(DevData.Housekeeping).GetAsync($"{Api}/hotel/requests"), HttpStatusCode.Forbidden);
        Done("Le service d'étage (sans stay.requests) est refusé.");
        await ExpectAsync(Client(DevData.Agent).GetAsync($"{Api}/hotel/requests"), HttpStatusCode.Forbidden);
        Done("Un agent ATOO est refusé : les demandes restent entre le voyageur et son hôtel.");
    }

    private HttpClient Client(DevPerson person)
    {
        var client = new HttpClient { BaseAddress = new Uri(serviceUrl) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", DevTokens.For(person, secret));
        _clients.Add(client);
        return client;
    }

    /// <summary>Ouvre le canal temps réel d'une personne et note chaque changement reçu.</summary>
    private async Task ConnectAsync(DevPerson person)
    {
        var received = _events.GetOrAdd(person.Role, _ => new ConcurrentQueue<string>());
        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(new Uri(serviceUrl), "/hubs/stay-services"),
                options => options.AccessTokenProvider = () => Task.FromResult<string?>(DevTokens.For(person, secret)))
            .Build();

        hub.On<JsonElement>("ServiceRequestUpdated", e => received.Enqueue(e.GetProperty("change").GetString() ?? "?"));
        await hub.StartAsync();
        _hubs.Add(hub);
    }

    private async Task WaitForEventAsync(DevPerson person, string change)
    {
        var received = _events.GetOrAdd(person.Role, _ => new ConcurrentQueue<string>());
        var deadline = DateTime.UtcNow + EventTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (received.Contains(change))
            {
                Done($"Temps réel : {person.Name} a reçu « {change} ».");
                return;
            }
            await Task.Delay(50);
        }
        throw new DemoFailure($"{person.Name} n'a pas reçu « {change} » en {EventTimeout.TotalSeconds} s.");
    }

    private static async Task<HttpResponseMessage> ExpectAsync(Task<HttpResponseMessage> sending, HttpStatusCode expected)
    {
        var response = await sending;
        if (response.StatusCode != expected)
        {
            var body = await response.Content.ReadAsStringAsync();
            throw new DemoFailure(
                $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.PathAndQuery} : " +
                $"attendu {(int)expected}, reçu {(int)response.StatusCode}. {body}");
        }
        return response;
    }

    /// <summary>Un refus attendu, avec son code d'erreur stable.</summary>
    private static async Task ExpectProblemAsync(Task<HttpResponseMessage> sending, HttpStatusCode expected, string? code)
    {
        var response = await ExpectAsync(sending, expected);
        if (code is null)
        {
            return;
        }
        var problem = await ReadAsync(response);
        var actual = problem.TryGetProperty("code", out var value) ? value.GetString() : null;
        if (actual != code)
        {
            throw new DemoFailure($"Code attendu {code}, reçu {actual ?? "aucun"}.");
        }
        Done($"Refusé comme prévu : {code}.");
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    private static void Step(string title)
    {
        Console.WriteLine();
        Console.WriteLine(title);
    }

    private static void Done(string line) => Console.WriteLine($"   ✔ {line}");

    private async Task DisconnectAsync()
    {
        foreach (var hub in _hubs)
        {
            await hub.DisposeAsync();
        }
    }

    public void Dispose()
    {
        _clients.ForEach(c => c.Dispose());
    }

    /// <summary>Une étape n'a pas donné le résultat attendu : la démo s'arrête et dit laquelle.</summary>
    private sealed class DemoFailure(string message) : Exception(message);
}
