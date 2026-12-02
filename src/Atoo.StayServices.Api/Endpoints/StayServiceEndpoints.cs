using System.Security.Claims;
using Atoo.StayServices.Api.Application;
using Atoo.StayServices.Api.Security;

namespace Atoo.StayServices.Api.Endpoints;

/// <summary>
/// Routes HTTP du service (docs/contrat-services-sejour.md). QUI agit est lu
/// dans le jeton, jamais dans l'URL ou le corps : un voyageur ne peut pas se
/// faire passer pour un autre, un employé ne peut pas viser un autre hôtel.
/// </summary>
public static class StayServiceEndpoints
{
    public const string Prefix = "/api/v1/stay-services";

    public static IEndpointRouteBuilder MapStayServiceEndpoints(this IEndpointRouteBuilder routes)
    {
        MapGuestRoutes(routes.MapGroup($"{Prefix}/client/stays/{{reference}}").RequireAuthorization(AtooPolicies.Client));
        MapHotelRoutes(routes.MapGroup($"{Prefix}/hotel").RequireAuthorization(AtooPolicies.StayRequests));
        return routes;
    }

    private static void MapGuestRoutes(RouteGroupBuilder stay)
    {
        stay.MapGet("/requests", (string reference, ClaimsPrincipal user, StayRequestService requests, CancellationToken ct) =>
            requests.ListForGuestAsync(CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), ct));

        stay.MapPost("/requests", async (
            string reference, SubmitRequestBody? body, ClaimsPrincipal user, HttpContext http, StayRequestService requests, CancellationToken ct) =>
        {
            var created = await requests.SubmitAsync(
                CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), await RequestGuards.GuestTokenAsync(http),
                body ?? throw new RuleException(RuleCode.InvalidRequest, "Demande requise."), ct);
            return Results.Created($"{http.Request.Path}/{created.PublicId}", created);
        });

        stay.MapPost("/requests/{requestId:guid}/cancel", (
            string reference, Guid requestId, ClaimsPrincipal user, StayRequestService requests, CancellationToken ct) =>
            requests.CancelAsync(CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), requestId, ct));

        // 204 tant que le voyageur n'a pas donné d'avis : ce n'est pas une erreur.
        stay.MapGet("/feedback", async (string reference, ClaimsPrincipal user, FeedbackService feedback, CancellationToken ct) =>
            await feedback.GetForGuestAsync(CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), ct) is { } found
                ? Results.Ok(found)
                : Results.NoContent());

        stay.MapPut("/feedback", async (
            string reference, RateStayBody? body, ClaimsPrincipal user, HttpContext http, FeedbackService feedback, CancellationToken ct) =>
            await feedback.RateAsync(
                CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), await RequestGuards.GuestTokenAsync(http),
                body ?? throw new RuleException(RuleCode.InvalidRequest, "Avis requis."), ct));
    }

    private static void MapHotelRoutes(RouteGroupBuilder hotel)
    {
        hotel.MapGet("/requests", (ClaimsPrincipal user, StayRequestService requests, CancellationToken ct) =>
            requests.ListForHotelAsync(CallerIdentity.RequireHotelId(user), ct));

        hotel.MapGet("/reservations/{reference}", (string reference, ClaimsPrincipal user, StayRequestService requests, CancellationToken ct) =>
            requests.FileAsync(CallerIdentity.RequireHotelId(user), RequestGuards.ValidReference(reference), ct));

        hotel.MapPost("/requests/{requestId:guid}/accept", (
            Guid requestId, AcceptRequestBody? body, ClaimsPrincipal user, StayRequestService requests, CancellationToken ct) =>
            requests.AcceptAsync(CallerIdentity.RequireHotelId(user), CallerIdentity.RequireSubjectId(user), requestId,
                body ?? new AcceptRequestBody(null, null, null, null), ct));

        hotel.MapPost("/requests/{requestId:guid}/start", (
            Guid requestId, ClaimsPrincipal user, StayRequestService requests, CancellationToken ct) =>
            requests.StartAsync(CallerIdentity.RequireHotelId(user), CallerIdentity.RequireSubjectId(user), requestId, ct));

        hotel.MapPost("/requests/{requestId:guid}/done", (
            Guid requestId, ClaimsPrincipal user, StayRequestService requests, CancellationToken ct) =>
            requests.CompleteAsync(CallerIdentity.RequireHotelId(user), CallerIdentity.RequireSubjectId(user), requestId, ct));

        hotel.MapPost("/requests/{requestId:guid}/decline", (
            Guid requestId, DeclineRequestBody? body, ClaimsPrincipal user, StayRequestService requests, CancellationToken ct) =>
            requests.DeclineAsync(CallerIdentity.RequireHotelId(user), CallerIdentity.RequireSubjectId(user), requestId,
                body ?? new DeclineRequestBody(null), ct));

        hotel.MapPatch("/requests/{requestId:guid}", (
            Guid requestId, AssignRequestBody? body, ClaimsPrincipal user, StayRequestService requests, CancellationToken ct) =>
            requests.AssignAsync(CallerIdentity.RequireHotelId(user), requestId,
                body ?? throw new RuleException(RuleCode.InvalidRequest, "Responsable requis (null pour personne)."), ct));
    }
}
