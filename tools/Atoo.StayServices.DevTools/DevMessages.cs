using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Atoo.StayServices.DevTools;

/// <summary>
/// Publie, sur le RabbitMQ local, les messages d'arrivée et de départ que le
/// service Hébergement enverra : exchange <c>atoo.reservation</c>, mêmes clés
/// de routage, même enveloppe (atoo-contracts). Le service les reçoit donc
/// exactement comme en production.
/// </summary>
/// <remarks>
/// Publication par l'API de gestion de RabbitMQ, avec le compte admin de TEST
/// d'atoo-infra : le compte <c>sejour</c> ne peut que lire ses files, et
/// c'est voulu. Aucune valeur de secret n'est affichée.
/// </remarks>
internal static class DevMessages
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Référence d'un séjour de démonstration, nouvelle à chaque arrivée (un départ est définitif).</summary>
    public static string NewReference() => $"DEMO-{DateTime.Now:yyyyMMdd-HHmmss}";

    /// <summary>
    /// Identifiant de réservation tiré de la référence : <c>depart</c> n'a
    /// besoin que de la référence affichée par <c>arrivee</c>.
    /// </summary>
    public static Guid ReservationIdOf(string reference) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"atoo-demo:{reference.ToUpperInvariant()}"))[..16]);

    /// <summary>Le voyageur de test arrive dans l'hôtel de démonstration.</summary>
    public static Task CheckInAsync(string reference, Guid guest, string room, string? guestName, IReadOnlyDictionary<string, string> env)
    {
        var data = new Dictionary<string, object?>
        {
            ["reservationId"] = ReservationIdOf(reference),
            ["reference"] = reference,
            ["establishmentId"] = DevData.HotelId,
            ["clientSubject"] = guest,
            ["checkedInAt"] = DateTimeOffset.UtcNow,
            ["checkOut"] = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2)),
            ["rooms"] = new[] { new { unitId = Guid.NewGuid(), code = room } },
            ["establishment"] = new { name = "Hôtel de démonstration", email = (string?)null },
        };
        // Champ demandé à Hébergement, pas encore au contrat : envoyé seulement si on le donne.
        if (guestName is not null)
        {
            data["guestName"] = guestName;
        }
        return PublishAsync("stay.checked_in", data, env);
    }

    /// <summary>Le voyageur de test quitte l'hôtel : le séjour est terminé.</summary>
    public static Task CheckOutAsync(string reference, Guid guest, IReadOnlyDictionary<string, string> env) =>
        PublishAsync("stay.checked_out", new
        {
            reservationId = ReservationIdOf(reference),
            reference,
            establishmentId = DevData.HotelId,
            clientSubject = guest,
            checkedOutAt = DateTimeOffset.UtcNow,
            establishment = new { name = "Hôtel de démonstration", email = (string?)null },
        }, env);

    private static async Task PublishAsync(string type, object data, IReadOnlyDictionary<string, string> env)
    {
        var envelope = JsonSerializer.Serialize(new
        {
            messageId = Guid.NewGuid(),
            type,
            version = 1,
            occurredAt = DateTimeOffset.UtcNow,
            producer = "hebergement-service",
            correlationId = $"devtools-{Guid.NewGuid():N}"[..20],
            data,
        }, Json);

        var port = env.TryGetValue("RABBITMQ_UI_PORT", out var ui) && ui.Length > 0 ? ui : "15672";
        var vhost = Uri.EscapeDataString(env.TryGetValue("RABBITMQ_VHOST", out var v) && v.Length > 0 ? v : "atoo-dev");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://localhost:{port}/api/exchanges/{vhost}/atoo.reservation/publish")
        {
            Content = JsonContent.Create(new
            {
                properties = new { content_type = "application/json", delivery_mode = 2 },
                routing_key = $"{type}.v1",
                payload = envelope,
                payload_encoding = "string",
            }),
        };
        var credentials = $"{DevInfra.Require(env, "RABBITMQ_ADMIN_USER")}:{DevInfra.Require(env, "RABBITMQ_ADMIN_PASSWORD")}";
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials)));

        using var response = await Http.SendAsync(request);
        var routed = response.IsSuccessStatusCode
            && (await response.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("routed", out var r) && r.GetBoolean();
        if (!routed)
        {
            // Le statut seul : la réponse de RabbitMQ n'est jamais recopiée.
            throw new InvalidOperationException(
                $"RabbitMQ n'a pas acheminé {type} (HTTP {(int)response.StatusCode}). atoo-infra est-il lancé, avec ses files sejour.* ?");
        }
    }
}
