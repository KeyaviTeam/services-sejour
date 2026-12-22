using System.Security.Claims;
using Atoo.StayServices.Api.Application;
using Atoo.StayServices.Api.Security;
using Atoo.StayServices.Api.Supervision;

namespace Atoo.StayServices.Api.Endpoints;

/// <summary>
/// Routes HTTP du service (docs/contrat-services-sejour.md). QUI agit est lu
/// dans le jeton, jamais dans l'URL ou le corps : un voyageur ne peut pas se
/// faire passer pour un autre. L'hôtel d'un employé vient de l'en-tête
/// <c>X-Establishment-Id</c>, lu seulement APRÈS la vérification de ses droits
/// sur cet hôtel (<see cref="CallerIdentity.RequireHotelId"/>).
/// </summary>
public static class StayServiceEndpoints
{
    public const string Prefix = "/api/v1/stay-services";

    /// <summary>
    /// Routes internes : bloquées par la passerelle (<c>/api/v1/internal/**</c>),
    /// appelées seulement sur le réseau des services, avec un jeton de compte
    /// de service listé dans <c>Atoo:Keycloak:ServiceApplications</c>.
    /// </summary>
    public const string InternalPrefix = "/api/v1/internal/stay-services";

    public static IEndpointRouteBuilder MapStayServiceEndpoints(this IEndpointRouteBuilder routes)
    {
        MapGuestRoutes(routes.MapGroup($"{Prefix}/client/stays/{{reference}}").RequireAuthorization(AtooPolicies.Client));
        MapHotelRoutes(routes.MapGroup($"{Prefix}/hotel").RequireAuthorization(AtooPolicies.StayRequests));
        MapHotelMenuRoutes(routes.MapGroup($"{Prefix}/hotel/menu"));
        MapTemplateRoutes(routes.MapGroup($"{Prefix}/backoffice/menu-template").RequireAuthorization(AtooPolicies.MenuTemplate));
        MapReceptionistRoutes(routes.MapGroup(InternalPrefix).RequireAuthorization(AtooPolicies.InternalReceptionist));

        // Les avis des voyageurs, lus par l'équipe ATOO (platform.reservations.read).
        routes.MapGet($"{Prefix}/backoffice/feedback", (int? days, Guid? establishmentId, FeedbackService feedback, CancellationToken ct) =>
            feedback.ListForBackofficeAsync(days, establishmentId, ct)).RequireAuthorization(AtooPolicies.FeedbackRead);

        // Même lecture, au format StayReview v1 (groupé, en pages) : celle que les fronts doivent utiliser.
        routes.MapGet($"{Prefix}/backoffice/reviews", (
            int? days, Guid? establishmentId, int? limit, string? cursor, FeedbackService feedback, CancellationToken ct) =>
            feedback.PageForBackofficeAsync(days, establishmentId, limit, cursor, ct)).RequireAuthorization(AtooPolicies.FeedbackRead);

        MapHealthRoutes(routes.MapGroup($"{Prefix}/backoffice/health").RequireAuthorization(AtooPolicies.HealthRead));
        return routes;
    }

    /// <summary>« Santé d'Atoo » (back-office) : les mesures de la plateforme, en lecture seule.</summary>
    private static void MapHealthRoutes(RouteGroupBuilder health)
    {
        health.MapGet("/overview", (HealthReader reader, CancellationToken ct) => reader.OverviewAsync(ct));
        health.MapGet("/services/{code}", (string code, string? period, HealthReader reader, CancellationToken ct) => reader.ServiceAsync(code, period, ct));
        health.MapGet("/watch", (HealthReader reader, CancellationToken ct) => reader.WatchAsync(ct));
    }

    /// <summary>Réceptionniste virtuel (Communication) : lire la carte, créer une demande au nom du voyageur.</summary>
    private static void MapReceptionistRoutes(RouteGroupBuilder internalRoutes)
    {
        internalRoutes.MapGet("/establishments/{establishmentId:guid}/menu", (Guid establishmentId, MenuService menu, CancellationToken ct) =>
            menu.MenuForReceptionistAsync(establishmentId, ct));

        internalRoutes.MapPost("/stays/{reference}/requests", async (
            string reference, InternalRequestBody? body, HttpContext http, StayRequestService requests, CancellationToken ct) =>
        {
            var (request, created) = await requests.SubmitForCallerAsync(
                RequestGuards.ValidReference(reference),
                body ?? throw new RuleException(RuleCode.InvalidRequest, "Demande requise."), ct);
            return created ? Results.Created($"{http.Request.Path}/{request.PublicId}", request) : Results.Ok(request);
        });
    }

    private static void MapGuestRoutes(RouteGroupBuilder stay)
    {
        stay.MapGet("/requests", (string reference, ClaimsPrincipal user, StayRequestService requests, CancellationToken ct) =>
            requests.ListForGuestAsync(CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), ct));

        stay.MapPost("/requests", async (
            string reference, SubmitRequestBody? body, ClaimsPrincipal user, HttpContext http, StayRequestService requests, CancellationToken ct) =>
        {
            var created = await requests.SubmitAsync(
                CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference),
                body ?? throw new RuleException(RuleCode.InvalidRequest, "Demande requise."), ct);
            return Results.Created($"{http.Request.Path}/{created.PublicId}", created);
        });

        stay.MapGet("/rooms", (string reference, ClaimsPrincipal user, StayRequestService requests, CancellationToken ct) =>
            requests.RoomsForGuestAsync(CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), ct));

        stay.MapGet("/menu", (string reference, ClaimsPrincipal user, MenuService menu, CancellationToken ct) =>
            menu.GuestMenuAsync(CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), ct));

        stay.MapPost("/orders", async (
            string reference, OrderBody? body, ClaimsPrincipal user, HttpContext http, StayRequestService requests, CancellationToken ct) =>
        {
            var created = await requests.OrderAsync(
                CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference),
                body ?? throw new RuleException(RuleCode.InvalidOrder, "Commande requise."), ct);
            return Results.Created($"{Prefix}/client/stays/{reference}/requests/{created.PublicId}", created);
        });

        stay.MapPost("/requests/{requestId:guid}/approve", (
            string reference, Guid requestId, ClaimsPrincipal user, StayRequestService requests, CancellationToken ct) =>
            requests.ApproveAsync(CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), requestId, ct));

        stay.MapPost("/requests/{requestId:guid}/cancel", (
            string reference, Guid requestId, ClaimsPrincipal user, StayRequestService requests, CancellationToken ct) =>
            requests.CancelAsync(CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), requestId, ct));

        // 204 tant que le voyageur n'a pas donné d'avis : ce n'est pas une erreur.
        stay.MapGet("/feedback", async (string reference, ClaimsPrincipal user, FeedbackService feedback, CancellationToken ct) =>
            await feedback.GetForGuestAsync(CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference), ct) is { } found
                ? Results.Ok(found)
                : Results.NoContent());

        stay.MapPut("/feedback", (
            string reference, RateStayBody? body, ClaimsPrincipal user, FeedbackService feedback, CancellationToken ct) =>
            feedback.RateAsync(
                CallerIdentity.RequireSubjectId(user), RequestGuards.ValidReference(reference),
                body ?? throw new RuleException(RuleCode.InvalidRequest, "Avis requis."), ct));
    }

    /// <summary>La carte de l'hôtel : lire avec <c>tarifs.view</c>, changer avec <c>tarifs.update</c>.</summary>
    private static void MapHotelMenuRoutes(RouteGroupBuilder menu)
    {
        menu.MapGet("", (HttpContext http, MenuService service, CancellationToken ct) =>
            service.HotelMenuAsync(CallerIdentity.RequireHotelId(http), ct)).RequireAuthorization(AtooPolicies.MenuRead);

        menu.MapPost("/items", async (MenuItemBody? body, HttpContext http, MenuService service, CancellationToken ct) =>
        {
            var created = await service.CreateAsync(CallerIdentity.RequireHotelId(http), body!, ct);
            return Results.Created($"{Prefix}/hotel/menu/items/{created.Id}", created);
        }).RequireAuthorization(AtooPolicies.MenuWrite);

        menu.MapPut("/items/{itemId:guid}", (Guid itemId, MenuItemBody? body, HttpContext http, MenuService service, CancellationToken ct) =>
            service.UpdateAsync(CallerIdentity.RequireHotelId(http), itemId, body!, ct)).RequireAuthorization(AtooPolicies.MenuWrite);

        menu.MapDelete("/items/{itemId:guid}", async (Guid itemId, HttpContext http, MenuService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(CallerIdentity.RequireHotelId(http), itemId, ct);
            return Results.NoContent();
        }).RequireAuthorization(AtooPolicies.MenuWrite);

        menu.MapPut("/order", (ReorderBody? body, HttpContext http, MenuService service, CancellationToken ct) =>
            service.ReorderAsync(CallerIdentity.RequireHotelId(http), body!, ct)).RequireAuthorization(AtooPolicies.MenuWrite);
    }

    /// <summary>La carte de départ, tenue par l'équipe ATOO (<c>platform.settings.manage</c>).</summary>
    private static void MapTemplateRoutes(RouteGroupBuilder template)
    {
        template.MapGet("", (MenuService service, CancellationToken ct) => service.TemplateAsync(ct));

        template.MapPost("/items", async (MenuItemBody? body, MenuService service, CancellationToken ct) =>
        {
            var created = await service.CreateTemplateItemAsync(body!, ct);
            return Results.Created($"{Prefix}/backoffice/menu-template/items/{created.Id}", created);
        });

        template.MapPut("/items/{itemId:guid}", (Guid itemId, MenuItemBody? body, MenuService service, CancellationToken ct) =>
            service.UpdateTemplateItemAsync(itemId, body!, ct));

        template.MapDelete("/items/{itemId:guid}", async (Guid itemId, MenuService service, CancellationToken ct) =>
        {
            await service.DeleteTemplateItemAsync(itemId, ct);
            return Results.NoContent();
        });

        template.MapPut("/order", (ReorderBody? body, MenuService service, CancellationToken ct) => service.ReorderTemplateAsync(body!, ct));
    }

    private static void MapHotelRoutes(RouteGroupBuilder hotel)
    {
        hotel.MapGet("/requests", (HttpContext http, StayRequestService requests, CancellationToken ct) =>
            requests.ListForHotelAsync(CallerIdentity.RequireHotelId(http), ct));

        hotel.MapPost("/requests", async (
            HotelSubmitRequestBody? body, ClaimsPrincipal user, HttpContext http, StayRequestService requests, CancellationToken ct) =>
        {
            var request = body ?? throw new RuleException(RuleCode.InvalidRequest, "Demande requise.");
            var created = await requests.SubmitForHotelAsync(CallerIdentity.RequireHotelId(http), CallerIdentity.RequireSubjectId(user),
                RequestGuards.ValidReference(request.Reference ?? string.Empty), request, ct);
            return Results.Created($"{http.Request.Path}/{created.PublicId}", created);
        });

        hotel.MapGet("/reservations/{reference}", (string reference, HttpContext http, StayRequestService requests, CancellationToken ct) =>
            requests.FileAsync(CallerIdentity.RequireHotelId(http), RequestGuards.ValidReference(reference), ct));

        hotel.MapPost("/requests/{requestId:guid}/accept", (
            Guid requestId, AcceptRequestBody? body, ClaimsPrincipal user, HttpContext http, StayRequestService requests, CancellationToken ct) =>
            requests.AcceptAsync(CallerIdentity.RequireHotelId(http), CallerIdentity.RequireSubjectId(user), requestId,
                body ?? new AcceptRequestBody(null, null, null, null), ct));

        hotel.MapPost("/requests/{requestId:guid}/start", (
            Guid requestId, ClaimsPrincipal user, HttpContext http, StayRequestService requests, CancellationToken ct) =>
            requests.StartAsync(CallerIdentity.RequireHotelId(http), CallerIdentity.RequireSubjectId(user), requestId, ct));

        hotel.MapPost("/requests/{requestId:guid}/done", (
            Guid requestId, ClaimsPrincipal user, HttpContext http, StayRequestService requests, CancellationToken ct) =>
            requests.CompleteAsync(CallerIdentity.RequireHotelId(http), CallerIdentity.RequireSubjectId(user), requestId, ct));

        hotel.MapPost("/requests/{requestId:guid}/decline", (
            Guid requestId, DeclineRequestBody? body, ClaimsPrincipal user, HttpContext http, StayRequestService requests, CancellationToken ct) =>
            requests.DeclineAsync(CallerIdentity.RequireHotelId(http), CallerIdentity.RequireSubjectId(user), requestId,
                body ?? new DeclineRequestBody(null), ct));

        hotel.MapPatch("/requests/{requestId:guid}", (
            Guid requestId, AssignRequestBody? body, HttpContext http, StayRequestService requests, CancellationToken ct) =>
            requests.AssignAsync(CallerIdentity.RequireHotelId(http), requestId,
                body ?? throw new RuleException(RuleCode.InvalidRequest, "Responsable requis (null pour personne)."), ct));
    }
}
