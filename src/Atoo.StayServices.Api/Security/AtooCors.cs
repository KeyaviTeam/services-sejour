using Atoo.StayServices.Api.Common;

namespace Atoo.StayServices.Api.Security;

/// <summary>
/// Origines web autorisées à appeler le service depuis un navigateur
/// (Atoo Business). L'application mobile n'est pas concernée :
/// le CORS est une règle des navigateurs uniquement.
/// </summary>
public static class AtooCors
{
    public const string SectionName = "Atoo:Cors:AllowedOrigins";

    public static IServiceCollection AddAtooCors(this IServiceCollection services, IConfiguration configuration)
    {
        // Liste explicite, jamais « * » : une origine absente de la
        // configuration est refusée. Liste vide = aucun navigateur autorisé.
        var origins = configuration.GetSection(SectionName).Get<string[]>() ?? [];

        services.AddCors(cors => cors.AddDefaultPolicy(policy => policy
            .WithOrigins(origins)
            // L'authentification passe par l'en-tête Authorization, pas par
            // des cookies : inutile (et risqué) d'autoriser les credentials.
            // X-Establishment-Id : l'hôtel choisi dans Atoo Business.
            // X-Trace-Id : l'identifiant de trace, s'il est fourni.
            // X-Requested-With et X-SignalR-User-Agent : envoyés par le client SignalR.
            .WithHeaders("Authorization", "Content-Type", StaffHeaders.Establishment, TraceIds.Header,
                "X-Requested-With", "X-SignalR-User-Agent")
            // L'appli web peut lire l'identifiant de trace (à citer au
            // support) et le délai d'attente après un refus pour excès.
            .WithExposedHeaders(TraceIds.Header, "Retry-After")
            .WithMethods("GET", "POST", "PUT", "PATCH")));

        return services;
    }
}
