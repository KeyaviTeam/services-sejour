namespace Atoo.StayServices.DevTools;

/// <summary>
/// Faux service Réservation : répond comme le vrai endpoint attendu
/// (docs/notes-equipes/reservation.md), avec les réservations de <see cref="DevData"/>.
/// </summary>
/// <remarks>
/// Il applique la même règle que le vrai : une réservation n'est rendue qu'au
/// voyageur à qui elle appartient (lu dans son jeton). Écoute sur 127.0.0.1
/// seulement : rien n'est joignable depuis le réseau. Port 8090, pour pouvoir
/// tourner à côté de celui du service Communication (8089).
/// </remarks>
internal static class FakeReservationService
{
    public const string Url = "http://127.0.0.1:8090";

    public static async Task<int> RunAsync(string[] args, string secret)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        builder.WebHost.UseUrls(Url);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var app = builder.Build();

        app.MapGet("/api/v1/booking/reservations/{reference}", (string reference, HttpRequest request) =>
        {
            var token = request.Headers.Authorization.ToString();
            var guestId = token.StartsWith("Bearer ", StringComparison.Ordinal)
                ? DevTokens.VerifyGuest(token["Bearer ".Length..], secret)
                : null;
            if (guestId is null)
            {
                Log($"401  {reference} : jeton absent ou invalide");
                return Results.Unauthorized();
            }

            // Inexistante ou à un autre voyageur : même réponse, comme le vrai.
            var reservation = DevData.Reservations.FirstOrDefault(r =>
                string.Equals(r.Reference, reference, StringComparison.OrdinalIgnoreCase));
            if (reservation is null || reservation.OwnerId != guestId)
            {
                Log($"404  {reference} : introuvable pour ce voyageur");
                return Results.NotFound();
            }

            Log($"200  {reference} ({reservation.Status})");
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            return Results.Ok(new
            {
                reference = reservation.Reference,
                establishmentPublicId = DevData.HotelId,
                guestName = reservation.GuestName,
                roomNumber = reservation.Room,
                checkIn = today,
                checkOut = today.AddDays(2),
                status = reservation.Status,
                timeZone = "Africa/Abidjan",
            });
        });

        Console.WriteLine($"Faux service Réservation sur {Url} (Ctrl+C pour arrêter).");
        Console.WriteLine("Réservations : " + string.Join(", ", DevData.Reservations.Select(r => $"{r.Reference} ({r.GuestName}, {r.Status})")));
        await app.RunAsync();
        return 0;
    }

    private static void Log(string line) => Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {line}");
}
