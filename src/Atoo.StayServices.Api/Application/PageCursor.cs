using System.Text;

namespace Atoo.StayServices.Api.Application;

/// <summary>
/// Curseur de page opaque pour les fronts (base64 url). Il porte aujourd'hui
/// un décalage ; il pourra porter une clé (date, id) sans changer le contrat.
/// </summary>
public static class PageCursor
{
    private const string Prefix = "o:";

    public static string Write(int offset) =>
        Convert.ToBase64String(Encoding.ASCII.GetBytes(Prefix + offset)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>0 sans curseur ; curseur abîmé ou d'une autre forme : refusé, pas deviné.</summary>
    public static int Read(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return 0;
        }
        if (cursor.Length > 32)
        {
            throw Invalid();
        }
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            var text = Encoding.ASCII.GetString(Convert.FromBase64String(padded));
            return text.StartsWith(Prefix, StringComparison.Ordinal)
                && int.TryParse(text.AsSpan(Prefix.Length), System.Globalization.NumberStyles.None, null, out var offset)
                ? offset
                : throw Invalid();
        }
        catch (FormatException)
        {
            throw Invalid();
        }
    }

    private static RuleException Invalid() => new(RuleCode.InvalidRequest, "Curseur de page invalide.");
}
