using Atoo.StayServices.Api.Stays;
using Microsoft.AspNetCore.Authentication;

namespace Atoo.StayServices.Api.Common;

/// <summary>Contrôles d'entrée partagés par les routes.</summary>
internal static class RequestGuards
{
    /// <summary>
    /// La référence part dans l'URL d'un autre service et dans nos requêtes :
    /// on la refuse si elle contient autre chose que lettres, chiffres, « - » et « _ ».
    /// </summary>
    public static string ValidReference(string reference) =>
        StayReference.IsValid(reference)
            ? reference
            : throw new RuleException(RuleCode.InvalidRequest, "Référence de réservation invalide.");

    /// <summary>
    /// Le jeton du voyageur, transmis tel quel au service Réservation : c'est
    /// lui qui vérifie que la réservation appartient bien à ce voyageur.
    /// </summary>
    public static async Task<string> GuestTokenAsync(HttpContext http) =>
        await http.GetTokenAsync("access_token")
        ?? throw new InvalidOperationException("Jeton d'accès non conservé : SaveToken doit rester actif.");
}
