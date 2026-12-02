namespace Atoo.StayServices.DevTools;

/// <summary>Une personne de démonstration, et ce que son jeton lui permet.</summary>
/// <param name="Role">Nom à taper dans <c>jeton &lt;rôle&gt;</c>.</param>
/// <param name="Kind">CLIENT, EMPLOYEE ou BACKOFFICE, comme <c>principalType</c> chez Spring.</param>
internal sealed record DevPerson(string Role, string Name, Guid Id, string Kind, string[] Permissions, bool IsOwner = false);

/// <summary>Une réservation que le faux service Réservation connaît.</summary>
/// <param name="Status">Statut tel que le service Réservation l'écrira (CHECKED_IN = arrivée enregistrée).</param>
internal sealed record DevReservation(string Reference, Guid OwnerId, string GuestName, string? Room, string Status);

/// <summary>
/// Le petit monde de démonstration : le MÊME hôtel et les MÊMES personnes
/// que dans les outils du service Communication (identifiants fixes), pour
/// qu'une démo puisse enchaîner les deux services.
/// </summary>
/// <remarks>Ces données n'existent que sur le poste du développeur.</remarks>
internal static class DevData
{
    public static readonly Guid HotelId = Guid.Parse("6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b");

    public static readonly DevPerson Guest = new(
        "voyageur", "Awa Traoré", Guid.Parse("2b7c9e1a-3d4f-4a6b-8c2d-5e6f7a8b9c0d"), "CLIENT", []);

    public static readonly DevPerson OtherGuest = new(
        "voyageur2", "Jean Kouadio", Guid.Parse("7e8f9a0b-1c2d-4e3f-9a4b-5c6d7e8f9a0b"), "CLIENT", []);

    public static readonly DevPerson Receptionist = new(
        "receptionniste", "Koffi (réception)", Guid.Parse("3c4d5e6f-7a8b-4c9d-8e0f-1a2b3c4d5e6f"), "EMPLOYEE",
        ["reservations.read", "calls.answer", "messages.reply", "stay.requests"]);

    public static readonly DevPerson Manager = new(
        "gerant", "Mme Bamba (gérante)", Guid.Parse("4d5e6f7a-8b9c-4d0e-9f1a-2b3c4d5e6f7a"), "EMPLOYEE", [], IsOwner: true);

    /// <summary>Un employé qui décroche, mais ne traite pas les demandes : il doit être refusé.</summary>
    public static readonly DevPerson Housekeeping = new(
        "menage", "Service d'étage", Guid.Parse("5e6f7a8b-9c0d-4e1f-8a2b-3c4d5e6f7a8b"), "EMPLOYEE", ["calls.answer"]);

    public static readonly DevPerson Agent = new(
        "agent", "Agent support ATOO", Guid.Parse("8f9a0b1c-2d3e-4f5a-9b6c-7d8e9f0a1b2c"), "BACKOFFICE", ["support.conversations"]);

    public static readonly IReadOnlyList<DevPerson> People = [Guest, OtherGuest, Receptionist, Manager, Housekeeping, Agent];

    public static readonly IReadOnlyList<DevReservation> Reservations =
    [
        // Arrivée enregistrée : demandes et avis ouverts.
        new("DEMO-SEJOUR", Guest.Id, Guest.Name, "204", "CHECKED_IN"),
        // Confirmée, pas encore arrivée : ni demande, ni avis.
        new("DEMO-FUTUR", Guest.Id, Guest.Name, null, "CONFIRMED"),
        // Partie : plus de demande, mais l'avis reste possible.
        new("DEMO-PARTI", Guest.Id, Guest.Name, "112", "CHECKED_OUT"),
        // Celle d'un autre voyageur : Awa ne doit jamais y accéder.
        new("DEMO-AUTRE", OtherGuest.Id, OtherGuest.Name, "310", "CHECKED_IN"),
    ];

    public static DevPerson? FindPerson(string role) =>
        People.FirstOrDefault(p => string.Equals(p.Role, role, StringComparison.OrdinalIgnoreCase));
}
