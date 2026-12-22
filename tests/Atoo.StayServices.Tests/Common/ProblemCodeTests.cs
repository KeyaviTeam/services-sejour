
namespace Atoo.StayServices.Tests.Common;

/// <summary>
/// Les codes d'erreur sont un contrat lu par d'autres applications et
/// d'autres langages : ils ne doivent jamais changer par accident.
/// </summary>
public sealed class ProblemCodeTests
{
    /// <summary>Copie de docs/contrat-services-sejour.md, section « Erreurs ».</summary>
    public static TheoryData<RuleCode, string, int> Contract => new()
    {
        { RuleCode.InvalidRequest, "INVALID_REQUEST", 400 },
        { RuleCode.RequestNotFound, "REQUEST_NOT_FOUND", 404 },
        { RuleCode.StayNotInHouse, "STAY_NOT_IN_HOUSE", 409 },
        { RuleCode.StayNotStarted, "STAY_NOT_STARTED", 409 },
        { RuleCode.RequestStatusConflict, "REQUEST_STATUS_CONFLICT", 409 },
        { RuleCode.InvalidCategory, "INVALID_CATEGORY", 400 },
        { RuleCode.RequestEmpty, "REQUEST_EMPTY", 400 },
        { RuleCode.RequestTooLong, "REQUEST_TOO_LONG", 400 },
        { RuleCode.InvalidAmount, "INVALID_AMOUNT", 400 },
        { RuleCode.InvalidDelay, "INVALID_DELAY", 400 },
        { RuleCode.DeclineReasonRequired, "DECLINE_REASON_REQUIRED", 400 },
        { RuleCode.InvalidRating, "INVALID_RATING", 400 },
        { RuleCode.CommentTooLong, "COMMENT_TOO_LONG", 400 },
        { RuleCode.InvalidTag, "INVALID_TAG", 400 },
        { RuleCode.TooManyPendingRequests, "TOO_MANY_PENDING_REQUESTS", 429 },
        { RuleCode.ApiRateLimitExceeded, "API_RATE_LIMIT_EXCEEDED", 429 },
        { RuleCode.MeasuresUnavailable, "MEASURES_UNAVAILABLE", 503 },
        { RuleCode.InvalidMenuItem, "INVALID_MENU_ITEM", 400 },
        { RuleCode.MenuItemNotFound, "MENU_ITEM_NOT_FOUND", 404 },
        { RuleCode.MenuFull, "MENU_FULL", 409 },
        { RuleCode.InvalidOrder, "INVALID_ORDER", 400 },
        { RuleCode.ItemUnavailable, "ITEM_UNAVAILABLE", 409 },
        { RuleCode.MenuChanged, "MENU_CHANGED", 409 },
        { RuleCode.InvalidBookingTime, "INVALID_BOOKING_TIME", 400 },
        { RuleCode.PriceFixedByMenu, "PRICE_FIXED_BY_MENU", 409 },
        { RuleCode.AwaitingGuestApproval, "AWAITING_GUEST_APPROVAL", 409 },
        { RuleCode.NothingToApprove, "NOTHING_TO_APPROVE", 409 },
    };

    [Theory]
    [MemberData(nameof(Contract))]
    public void Chaque_regle_a_son_code_et_son_statut_HTTP(RuleCode rule, string code, int status)
    {
        Assert.Equal(code, ApiExceptionHandler.CodeOf(rule));
        Assert.Equal(status, ApiExceptionHandler.StatusOf(rule));
    }

    [Fact]
    public void Aucune_regle_n_est_oubliee_dans_le_contrat()
    {
        // Ajouter une règle sans la documenter (ni lui donner un statut) fait échouer ce test.
        var documented = Contract.Select(row => (RuleCode)row[0]).ToHashSet();
        Assert.Equal(Enum.GetValues<RuleCode>().ToHashSet(), documented);
    }
}
