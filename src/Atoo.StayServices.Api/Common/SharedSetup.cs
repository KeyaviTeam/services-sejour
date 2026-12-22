using System.Text.Json;
using System.Text.Json.Serialization;
using Atoo.StayServices.Api.Application;
using Atoo.StayServices.Api.Billing;
using Atoo.StayServices.Api.Messaging;
using Atoo.StayServices.Api.Realtime;
using Atoo.StayServices.Api.Security;
using Atoo.StayServices.Api.Stays;
using Atoo.StayServices.Api.Supervision;

namespace Atoo.StayServices.Api.Common;

/// <summary>Branchement du service : messages, séjours, traitements, temps réel, erreurs, horloge.</summary>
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
        // Comme pour la base et Keycloak : une configuration incomplète
        // empêche le démarrage, au lieu d'un échec au premier voyageur.
        services.AddOptions<RabbitMqOptions>()
            .Bind(configuration.GetSection(RabbitMqOptions.SectionName))
            .Validate(o => o.IsValid(),
                "RabbitMq : Host, VirtualHost, UserName et Password requis (mot de passe par l'environnement), "
                + "Prefetch entre 10 et 50, et seulement des files sejour.*.")
            .ValidateOnStart();
        services.AddHostedService<RabbitMqConsumer>();
        services.AddScoped<MessageProcessor>();
        services.AddScoped<StaffAccessService>();
        services.AddScoped<BackofficeAccessService>();
        services.AddScoped<MenuService>();

        // Notifications au voyageur (outbox → notification.send) et montants
        // livrés envoyés à la facturation.
        services.AddHostedService<OutboxPublisher>();
        services.AddScoped<OutboxDispatcher>();
        services.AddOptions<BillingOptions>().Bind(configuration.GetSection(BillingOptions.SectionName));
        services.AddOptions<ServiceAccountOptions>().Bind(configuration.GetSection(ServiceAccountOptions.SectionName));
        services.AddHttpClient(ServiceAccountTokens.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(10));
        services.AddHttpClient(HttpBillingClient.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(10));
        services.AddSingleton<ServiceAccountTokens>();
        services.AddSingleton<IBillingClient, HttpBillingClient>();
        services.AddScoped<BillingSender>();
        services.AddHostedService<BillingDispatcher>();
        services.AddScoped<StayEventService>();
        services.AddScoped<StayDirectory>();
        services.AddHttpContextAccessor();

        services.AddScoped<StayRequestService>();
        services.AddScoped<FeedbackService>();
        services.AddSingleton<IRequestNotifier, SignalRRequestNotifier>();

        // Page « Santé d'Atoo » du back-office : lecture de Prometheus. Sans
        // adresse, elle répond 503 et le reste du service n'en dépend pas.
        services.AddOptions<SupervisionOptions>().Bind(configuration.GetSection(SupervisionOptions.SectionName));
        services.AddHttpClient(PrometheusClient.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(8));
        services.AddSingleton<PrometheusClient>();
        services.AddSingleton<HealthCache>();
        services.AddSingleton<HealthReader>();

        services.AddSingleton(TimeProvider.System);
        services.AddExceptionHandler<ApiExceptionHandler>();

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
        routes.MapHub<StayServicesHub>(KeycloakAuthentication.RealtimePath, hub =>
            {
                // La connexion se ferme quand le jeton qui l'a ouverte expire :
                // l'appli se reconnecte avec un jeton neuf, et des droits
                // retirés entre-temps sont alors appliqués.
                hub.CloseOnAuthenticationExpiration = true;
            })
            .RequireAuthorization(AtooPolicies.Realtime);
        return routes;
    }
}
