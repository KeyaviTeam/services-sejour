using System.Text.Json;

namespace Atoo.StayServices.Tests.Support;

/// <summary>
/// Messages des autres services, dans l'enveloppe commune d'atoo-contracts
/// (<c>envelope.schema.json</c>), tels qu'ils arrivent dans les files.
/// </summary>
public static class TestMessages
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Une enveloppe complète, en JSON.</summary>
    public static string Envelope(string type, object data, Guid? messageId = null, int version = 1, DateTimeOffset? occurredAt = null) =>
        JsonSerializer.Serialize(new
        {
            messageId = messageId ?? Guid.NewGuid(),
            type,
            version,
            occurredAt = occurredAt ?? DateTimeOffset.UtcNow,
            producer = "hebergement-service",
            correlationId = "trace-test",
            data,
        }, Json);

    /// <summary>Contenu de <c>staff.access.updated</c> v1 (atoo-contracts).</summary>
    public static object StaffAccess(
        Guid hotel, Guid subject, string[] permissions, bool owner = false, bool revoked = false, long revision = 1) =>
        new { establishmentId = hotel, subject, owner, permissions, revoked, revision };

    /// <summary>
    /// Contenu de <c>stay.checked_in</c> v1 (atoo-contracts), avec le champ
    /// <c>establishment</c> que ce service ignore. <paramref name="guestName"/>
    /// absent : le champ n'est pas envoyé du tout (état actuel du contrat).
    /// </summary>
    public static Dictionary<string, object?> CheckedIn(
        Guid reservation, string reference, Guid hotel, Guid? guest, string[]? rooms = null, string? guestName = null)
    {
        var data = new Dictionary<string, object?>
        {
            ["reservationId"] = reservation,
            ["reference"] = reference,
            ["establishmentId"] = hotel,
            ["clientSubject"] = guest,
            ["checkedInAt"] = DateTimeOffset.UtcNow,
            ["checkOut"] = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(2)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["rooms"] = (rooms ?? ["204"]).Select(code => new { unitId = Guid.NewGuid(), code }).ToArray(),
            ["establishment"] = new { name = "Hôtel de test", email = (string?)null },
        };
        if (guestName is not null)
        {
            data["guestName"] = guestName;
        }
        return data;
    }

    /// <summary>Contenu de <c>stay.checked_out</c> v1 (atoo-contracts).</summary>
    public static object CheckedOut(Guid reservation, string reference, Guid hotel, Guid? guest) => new
    {
        reservationId = reservation,
        reference,
        establishmentId = hotel,
        clientSubject = guest,
        checkedOutAt = DateTimeOffset.UtcNow,
        establishment = new { name = "Hôtel de test", email = (string?)null },
    };

    /// <summary>Contenu de <c>stay.departure_passed</c> v1 (atoo-contracts) : l'heure <paramref name="departureAt"/> est passée.</summary>
    public static Dictionary<string, object?> DeparturePassed(Guid reservation, string reference, Guid hotel, Guid? guest, DateTimeOffset departureAt) => new()
    {
        ["reservationId"] = reservation,
        ["reference"] = reference,
        ["establishmentId"] = hotel,
        ["clientSubject"] = guest,
        ["checkOut"] = Day(departureAt),
        ["departureAt"] = departureAt,
        ["establishment"] = new { name = "Hôtel de test", email = (string?)null },
    };

    /// <summary>Contenu de <c>stay.extended</c> v1 (atoo-contracts) : nouvelle heure de départ <paramref name="departureAt"/>.</summary>
    public static Dictionary<string, object?> Extended(
        Guid reservation, string reference, Guid hotel, Guid? guest, DateTimeOffset departureAt, bool lateCheckout = false) => new()
    {
        ["reservationId"] = reservation,
        ["reference"] = reference,
        ["establishmentId"] = hotel,
        ["clientSubject"] = guest,
        ["checkOut"] = Day(departureAt),
        ["departureAt"] = departureAt,
        ["lateCheckout"] = lateCheckout,
        ["addedNights"] = lateCheckout ? 0 : 1,
        ["addedAmount"] = 25000,
        ["totalAmount"] = 75000,
        ["currency"] = "XOF",
        ["establishment"] = new { name = "Hôtel de test", email = (string?)null },
    };

    private static string Day(DateTimeOffset instant) =>
        DateOnly.FromDateTime(instant.UtcDateTime).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
