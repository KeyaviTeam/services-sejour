using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Diagnostics;

namespace Atoo.StayServices.Api.Common;

/// <summary>
/// Traduit une règle métier refusée en réponse <c>application/problem+json</c>
/// avec un <c>code</c> stable, que n'importe quel langage sait lire.
/// </summary>
/// <remarks>
/// Seules les <see cref="RuleException"/> sont traduites, et leur message
/// est écrit pour être montré. Toute autre exception reste une 500 sans
/// détail : on ne renvoie jamais un message technique au client.
/// </remarks>
public sealed partial class RuleProblemHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not RuleException rule)
        {
            return false;
        }

        httpContext.Response.StatusCode = StatusOf(rule.Code);
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails =
            {
                Status = httpContext.Response.StatusCode,
                Title = rule.Message,
                Extensions = { ["code"] = CodeOf(rule.Code) },
            },
        });
    }

    /// <summary><c>StayNotInHouse</c> → <c>STAY_NOT_IN_HOUSE</c> : le nom de l'énumération fait le contrat.</summary>
    public static string CodeOf(RuleCode code) => WordStart().Replace(code.ToString(), "_").ToUpperInvariant();

    public static int StatusOf(RuleCode code) => code switch
    {
        RuleCode.InvalidRequest
            or RuleCode.InvalidCategory
            or RuleCode.RequestEmpty
            or RuleCode.RequestTooLong
            or RuleCode.InvalidAmount
            or RuleCode.InvalidDelay
            or RuleCode.DeclineReasonRequired
            or RuleCode.InvalidRating
            or RuleCode.CommentTooLong => StatusCodes.Status400BadRequest,

        RuleCode.StayNotFound or RuleCode.RequestNotFound => StatusCodes.Status404NotFound,

        RuleCode.StayNotInHouse
            or RuleCode.StayNotStarted
            or RuleCode.RequestStatusConflict => StatusCodes.Status409Conflict,

        RuleCode.TooManyPendingRequests or RuleCode.TooManyRequests => StatusCodes.Status429TooManyRequests,
        RuleCode.ReservationServiceUnavailable => StatusCodes.Status503ServiceUnavailable,

        // Un code ajouté sans statut : un test le signale avant la mise en ligne.
        _ => StatusCodes.Status500InternalServerError,
    };

    // Début d'un mot : une majuscule après une minuscule (Stay|Not), ou une
    // majuscule seule suivie d'un mot. Le test du contrat fige la liste
    // complète : renommer un membre ne change pas un code en silence.
    [GeneratedRegex("(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex WordStart();
}
