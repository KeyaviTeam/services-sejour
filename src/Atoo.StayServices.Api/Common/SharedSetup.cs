using System.Text.Json;
using System.Text.Json.Serialization;
using Atoo.StayServices.Api.Application;
using Atoo.StayServices.Api.Realtime;
using Atoo.StayServices.Api.Security;
using Atoo.StayServices.Api.Stays;
using Microsoft.Extensions.Options;

namespace Atoo.StayServices.Api.Common;

/// <summary>Branchement du service : réservations, traitements, temps réel, erreurs, horloge.</summary>
public static class SharedSetup
{
    /// <summary>
    /// Énumérations écrites comme les applications les attendent déjà :
    /// <c>ROOM_SERVICE</c>, <c>IN_PROGRESS</c>. En toutes lettres, jamais en
    /// chiffres : stable si on réordonne une énumération.
    /// </summary>
    private static JsonStringEnumConverter EnumsAsText() => new(JsonNamingPolicy.SnakeCaseUpper, allowIntegerValues: false);

    public static IServiceCollection AddStayServices(this IServiceCollection services, IConfiguration configuration)
    {
        // Comme pour la base et le JWT : une configuration incomplète
        // empêche le démarrage, au lieu d'un échec au premier voyageur.
        services.AddOptions<ReservationServiceOptions>()
            .Bind(configuration.GetSection(ReservationServiceOptions.SectionName))
            .Validate(o => Uri.TryCreate(o.BaseUrl, UriKind.Absolute, out var url) && url.Scheme is "https" or "http",
                "ReservationService:BaseUrl doit être une adresse http(s) absolue.")
            .Validate(o => o.StayPath.Contains("{reference}", StringComparison.Ordinal),
                "ReservationService:StayPath doit contenir {reference}.")
            .Validate(o => o.InHouseStatuses.Length > 0, "ReservationService:InHouseStatuses est vide : aucune demande ne serait jamais possible.")
            .Validate(o => !o.InHouseStatuses.Intersect(o.DepartedStatuses, StringComparer.OrdinalIgnoreCase).Any(),
                "ReservationService : un statut ne peut pas vouloir dire à la fois « arrivé » et « parti ».")
            .Validate(o => o.TimeoutSeconds is >= 1 and <= 30, "ReservationService:TimeoutSeconds doit être entre 1 et 30.")
            .ValidateOnStart();

        services.AddHttpClient<IStayDirectory, HttpStayDirectory>((provider, http) =>
        {
            var options = provider.GetRequiredService<IOptions<ReservationServiceOptions>>().Value;
            http.BaseAddress = new Uri(options.BaseUrl);
            http.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        });

        services.AddScoped<StayRequestService>();
        services.AddScoped<FeedbackService>();
        services.AddSingleton<IRequestNotifier, SignalRRequestNotifier>();

        services.AddSingleton(TimeProvider.System);
        services.AddExceptionHandler<RuleProblemHandler>();

        services.ConfigureHttpJsonOptions(json => json.SerializerOptions.Converters.Add(EnumsAsText()));
        services.AddSignalR(signalR =>
        {
            // Le canal ne reçoit rien des applications : on borne au plus bas.
            signalR.MaximumReceiveMessageSize = 4 * 1024;
            signalR.EnableDetailedErrors = false;
        }).AddJsonProtocol(json => json.PayloadSerializerOptions.Converters.Add(EnumsAsText()));

        return services;
    }

    public static IEndpointRouteBuilder MapStayServicesHub(this IEndpointRouteBuilder routes)
    {
        routes.MapHub<StayServicesHub>(AtooAuthentication.RealtimePath);
        return routes;
    }
}
