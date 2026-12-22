using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Diagnostics;

namespace Atoo.StayServices.Api.Common;

/// <summary>
/// Traduit les exceptions en réponses au format commun (<see cref="ErrorBody"/>).
/// </summary>
/// <remarks>
/// Une <see cref="RuleException"/> devient son code stable et son message,
/// écrit pour être montré. Toute autre exception devient une 500
/// <c>INTERNAL_ERROR</c> sans détail : on ne renvoie jamais un message
/// technique au client ; il est dans les journaux, avec l'identifiant de trace.
/// </remarks>
public sealed partial class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is RuleException rule)
        {
            var code = CodeOf(rule.Code);
            LogRefused(logger, code, httpContext.Request.Path);
            await ApiErrors.WriteAsync(httpContext, StatusOf(rule.Code), code, rule.Message);
            return true;
        }

        if (exception is BadHttpRequestException bad)
        {
            // Corps JSON illisible, trop gros… : la faute du client, pas du service.
            LogBadRequest(logger, bad.StatusCode, httpContext.Request.Path);
            httpContext.Response.StatusCode = bad.StatusCode;
            await ApiErrors.WriteForStatusAsync(httpContext);
            return true;
        }

        LogInternalError(logger, exception, httpContext.Request.Path);
        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await ApiErrors.WriteForStatusAsync(httpContext);
        return true;
    }

    // Journaux : le code et le chemin, jamais le corps de la requête. Chaque
    // ligne porte aussi l'identifiant de trace (voir TraceIdMiddleware).
    [LoggerMessage(Level = LogLevel.Information, Message = "Refus {Code} sur {Path}")]
    private static partial void LogRefused(ILogger logger, string code, PathString path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Requête refusée ({Status}) sur {Path}")]
    private static partial void LogBadRequest(ILogger logger, int status, PathString path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Erreur interne sur {Path}")]
    private static partial void LogInternalError(ILogger logger, Exception exception, PathString path);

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
            or RuleCode.CommentTooLong
            or RuleCode.InvalidTag
            or RuleCode.InvalidMenuItem
            or RuleCode.InvalidOrder
            or RuleCode.InvalidBookingTime => StatusCodes.Status400BadRequest,

        RuleCode.RequestNotFound or RuleCode.MenuItemNotFound => StatusCodes.Status404NotFound,

        RuleCode.StayNotInHouse
            or RuleCode.StayNotStarted
            or RuleCode.RequestStatusConflict
            or RuleCode.MenuFull
            or RuleCode.ItemUnavailable
            or RuleCode.MenuChanged
            or RuleCode.PriceFixedByMenu
            or RuleCode.AwaitingGuestApproval
            or RuleCode.NothingToApprove => StatusCodes.Status409Conflict,

        RuleCode.TooManyPendingRequests or RuleCode.ApiRateLimitExceeded => StatusCodes.Status429TooManyRequests,

        RuleCode.MeasuresUnavailable => StatusCodes.Status503ServiceUnavailable,

        // Un code ajouté sans statut : un test le signale avant la mise en ligne.
        _ => StatusCodes.Status500InternalServerError,
    };

    // Début d'un mot : une majuscule après une minuscule (Stay|Not), ou une
    // majuscule seule suivie d'un mot. Le test du contrat fige la liste
    // complète : renommer un membre ne change pas un code en silence.
    [GeneratedRegex("(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex WordStart();
}
