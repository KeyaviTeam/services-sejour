using Atoo.StayServices.Api.Stays;

namespace Atoo.StayServices.Api.Common;

/// <summary>Contrôles d'entrée partagés par les routes.</summary>
internal static class RequestGuards
{
    /// <summary>
    /// La référence sert de clé dans nos requêtes : on la refuse si elle
    /// contient autre chose que lettres, chiffres, « - » et « _ ».
    /// </summary>
    public static string ValidReference(string reference) =>
        StayReference.IsValid(reference)
            ? reference
            : throw new RuleException(RuleCode.InvalidRequest, "Référence de réservation invalide.");
}
