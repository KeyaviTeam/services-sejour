using System.Security.Claims;
using System.Text.Json;
using Atoo.StayServices.Api.Operations;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Atoo.StayServices.Api.Security;

/// <summary>
/// Vérification des jetons Keycloak des deux realms (voyageurs, personnel),
/// puis politiques d'accès du service.
/// </summary>
/// <remarks>
/// <para>
/// <b>Fermé par défaut.</b> Tout endpoint exige un jeton valide, sauf ceux
/// qui déclarent explicitement <c>AllowAnonymous</c> (les sondes de santé).
/// </para>
/// <para>
/// <b>Deux realms, deux schémas.</b> Chaque realm a ses propres clés de
/// signature. Un schéma « aiguilleur » lit l'émetteur annoncé par le jeton
/// pour choisir le bon schéma, qui vérifie ensuite TOUT (signature, émetteur,
/// dates) : annoncer un faux émetteur ne fait que choisir le schéma qui
/// refusera le jeton.
/// </para>
/// </remarks>
public static class KeycloakAuthentication
{
    public const string SchemeName = "Keycloak";
    public const string BusinessScheme = "KeycloakBusiness";
    public const string ClientScheme = "KeycloakClient";

    /// <summary>Seul chemin où un jeton est accepté dans l'URL (connexion temps réel).</summary>
    public const string RealtimePath = "/hubs/stay-services";

    /// <summary>Nom du paramètre d'URL où le client SignalR met le jeton.</summary>
    private const string QueryToken = "access_token";

    /// <summary>Tolérance d'horloge entre serveurs.</summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    public static IServiceCollection AddAtooAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        // Une configuration incomplète empêche le démarrage, au lieu d'un
        // service qui refuserait tout (ou pire, accepterait trop).
        services.AddOptions<KeycloakOptions>()
            .Bind(configuration.GetSection(KeycloakOptions.SectionName))
            .Validate(o => o.IsValid(),
                $"{KeycloakOptions.SectionName} : BusinessIssuer et ClientIssuer doivent être deux adresses de realm "
                + "(…/realms/<nom>, sans « / » final), en HTTPS sauf si RequireHttpsMetadata vaut false, "
                + "et les listes d'applications non vides.")
            .ValidateOnStart();

        services.AddAuthentication(SchemeName)
            .AddPolicyScheme(SchemeName, "Keycloak (aiguillage par realm)", policy => policy.ForwardDefaultSelector = SelectRealmScheme)
            .AddJwtBearer(BusinessScheme)
            .AddJwtBearer(ClientScheme);

        // Lu au démarrage, une fois toute la configuration chargée (fichiers,
        // variables d'environnement), et pas au moment où ce code s'exécute.
        services.AddOptions<JwtBearerOptions>(BusinessScheme)
            .Configure<IOptions<KeycloakOptions>>((bearer, keycloak) => ConfigureBearer(bearer, keycloak.Value, BusinessScheme));
        services.AddOptions<JwtBearerOptions>(ClientScheme)
            .Configure<IOptions<KeycloakOptions>>((bearer, keycloak) => ConfigureBearer(bearer, keycloak.Value, ClientScheme));

        services.AddScoped<IAuthorizationHandler, StaffPermissionHandler>();
        services.AddScoped<IAuthorizationHandler, BackofficePermissionHandler>();
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(AtooPolicies.Client, p => p.RequireClaim(AtooClaims.Kind, CallerKinds.Guest))
            .AddPolicy(AtooPolicies.StayRequests, p => p
                .RequireClaim(AtooClaims.Kind, CallerKinds.Staff)
                .AddRequirements(new StaffPermissionRequirement(AtooPermissions.StayRequests)))
            .AddPolicy(AtooPolicies.Realtime, p => p
                .RequireClaim(AtooClaims.Kind, CallerKinds.Guest, CallerKinds.Staff)
                .AddRequirements(new StaffPermissionRequirement(AtooPermissions.StayRequests, GuestsToo: true)))
            .AddPolicy(AtooPolicies.MenuRead, p => p
                .RequireClaim(AtooClaims.Kind, CallerKinds.Staff)
                .AddRequirements(new StaffPermissionRequirement(AtooPermissions.TarifsView)))
            .AddPolicy(AtooPolicies.MenuWrite, p => p
                .RequireClaim(AtooClaims.Kind, CallerKinds.Staff)
                .AddRequirements(new StaffPermissionRequirement(AtooPermissions.TarifsUpdate)))
            .AddPolicy(AtooPolicies.MenuTemplate, p => p
                .RequireClaim(AtooClaims.Kind, CallerKinds.Backoffice)
                .AddRequirements(new BackofficePermissionRequirement(AtooPermissions.PlatformSettings)))
            .AddPolicy(AtooPolicies.FeedbackRead, p => p
                .RequireClaim(AtooClaims.Kind, CallerKinds.Backoffice)
                .AddRequirements(new BackofficePermissionRequirement(AtooPermissions.PlatformReservationsRead)))
            .AddPolicy(AtooPolicies.HealthRead, p => p
                .RequireClaim(AtooClaims.Kind, CallerKinds.Backoffice)
                .AddRequirements(new BackofficePermissionRequirement(AtooPermissions.PlatformSettings)))
            .AddPolicy(AtooPolicies.InternalReceptionist, p => p.RequireClaim(AtooClaims.Kind, CallerKinds.Service));

        return services;
    }

    /// <summary>
    /// Le jeton de la requête : l'en-tête <c>Authorization</c>, ou sur le
    /// canal temps réel seulement, le paramètre <c>access_token</c>.
    /// </summary>
    private static string? TokenOf(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return header["Bearer ".Length..].Trim();
        }

        // Exception unique à « jamais de jeton dans l'URL » : une connexion
        // WebSocket ne peut pas porter d'en-tête Authorization depuis un
        // navigateur. Les journaux du reverse proxy ne doivent pas
        // enregistrer les paramètres de ces URL (voir README, déploiement).
        var query = request.Query[QueryToken];
        return query.Count == 1 && request.Path.StartsWithSegments(RealtimePath) ? query[0] : null;
    }

    /// <summary>
    /// Choisit le schéma d'après l'émetteur ANNONCÉ par le jeton, non vérifié
    /// à ce stade. Tout ce qui n'annonce pas le realm des voyageurs part vers
    /// le schéma du personnel, qui le refusera s'il n'est pas de chez lui.
    /// </summary>
    private static string SelectRealmScheme(HttpContext http)
    {
        if (TokenOf(http.Request) is not { Length: > 0 } token)
        {
            return BusinessScheme;
        }

        try
        {
            var announced = new JsonWebToken(token).Issuer;
            var keycloak = http.RequestServices.GetRequiredService<IOptions<KeycloakOptions>>().Value;
            return string.Equals(announced, keycloak.ClientIssuer, StringComparison.Ordinal) ? ClientScheme : BusinessScheme;
        }
        catch (ArgumentException)
        {
            // Jeton illisible : le schéma du personnel le refusera proprement.
            return BusinessScheme;
        }
    }

    private static void ConfigureBearer(JwtBearerOptions bearer, KeycloakOptions keycloak, string scheme)
    {
        var issuer = scheme == ClientScheme ? keycloak.ClientIssuer : keycloak.BusinessIssuer;

        // Les clés publiques sont lues à cette adresse, puis gardées en
        // mémoire et relues quand Keycloak en change (rotation des clés).
        bearer.Authority = issuer;
        bearer.RequireHttpsMetadata = keycloak.RequireHttpsMetadata;

        // Garder les noms de claims tels que Keycloak les écrit (« sub »,
        // « azp »…), sans les renommer en URI longues.
        bearer.MapInboundClaims = false;

        // Ne jamais dire à l'appelant POURQUOI son jeton est refusé : c'est
        // une aide pour un attaquant. Le détail reste dans les journaux.
        bearer.IncludeErrorDetails = false;

        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,

            // Liste blanche : Keycloak signe en RS256. Un jeton « alg: none »,
            // signé en HMAC avec la clé publique comme secret (attaque
            // classique), ou un ancien jeton Spring HS256, est rejeté.
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],

            ValidateIssuer = true,
            ValidIssuer = issuer,

            // Keycloak ne met pas d'audience utile par défaut ; on vérifie à
            // la place l'application qui a obtenu le jeton (azp), dans
            // Classify : c'est ce qui empêche un jeton d'une autre appli du
            // realm d'ouvrir ce service.
            ValidateAudience = false,

            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = ClockSkew,

            AuthenticationType = scheme,
            NameClaimType = AtooClaims.Subject,
        };

        // Le jeton n'est transmis à personne : inutile de le garder en mémoire.
        bearer.SaveToken = false;

        bearer.Events = new JwtBearerEvents
        {
            // Même lecture que l'aiguillage : en-tête, ou paramètre d'URL sur
            // le seul canal temps réel.
            OnMessageReceived = context =>
            {
                context.Token = TokenOf(context.Request);
                return Task.CompletedTask;
            },
            OnTokenValidated = context =>
            {
                var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<KeycloakOptions>>().Value;
                var failure = Classify(context.Principal, scheme == ClientScheme, options);
                if (failure is not null)
                {
                    context.HttpContext.RequestServices.GetRequiredService<StayServicesMetrics>().TokenRejected();
                    context.Fail(failure);
                }
                return Task.CompletedTask;
            },
            OnAuthenticationFailed = context =>
            {
                context.HttpContext.RequestServices.GetRequiredService<StayServicesMetrics>().TokenRejected();
                // Seule précision donnée au client : « expiré », pour que l'appli
                // rafraîchisse son jeton au lieu de déconnecter. Aucune autre raison
                // (signature, émetteur…) n'est révélée.
                if (context.Exception is SecurityTokenExpiredException)
                {
                    ApiErrors.SetRefusal(context.HttpContext, CommonCodes.TokenExpired);
                }
                return Task.CompletedTask;
            },
        };
    }

    /// <summary>
    /// Règles que la signature seule ne garantit pas, puis pose de la nature
    /// de l'appelant (<see cref="AtooClaims.Kind"/>). Un jeton parfaitement
    /// signé par Keycloak peut quand même ne pas avoir sa place ici (jeton
    /// d'identité, appli du back-office, compte de service…).
    /// </summary>
    /// <returns>La raison du refus, ou <c>null</c> si le jeton est accepté.</returns>
    internal static string? Classify(ClaimsPrincipal? principal, bool guestRealm, KeycloakOptions options)
    {
        if (principal?.Identity is not ClaimsIdentity identity)
        {
            return "Jeton sans identité.";
        }

        // Le claim que SEUL ce service a le droit de poser est retiré s'il
        // arrive dans le jeton.
        foreach (var planted in identity.Claims.Where(c => c.Type == AtooClaims.Kind).ToList())
        {
            identity.RemoveClaim(planted);
        }

        // Un jeton d'identité ou de rafraîchissement est aussi signé par
        // Keycloak : il ne doit jamais ouvrir une API.
        if (principal.FindFirstValue(AtooClaims.TokenType) != AtooClaims.AccessTokenType)
        {
            return "Seuls les jetons d'accès sont acceptés.";
        }

        if (CallerIdentity.SubjectId(principal) is null)
        {
            return "Jeton sans sujet UUID.";
        }

        var application = principal.FindFirstValue(AtooClaims.AuthorizedParty) ?? string.Empty;
        var roles = RealmRoles(principal);

        if (guestRealm)
        {
            if (!options.GuestApplications.Contains(application, StringComparer.Ordinal) || !roles.Contains(KeycloakRoles.Guest))
            {
                return "Application ou rôle non admis pour un voyageur.";
            }
            identity.AddClaim(new Claim(AtooClaims.Kind, CallerKinds.Guest));
            return null;
        }

        // Compte de service : son nom DOIT correspondre au client qui a obtenu
        // le jeton. Une personne nommée « service-account-… » n'obtient rien.
        if (options.ServiceApplications.Contains(application, StringComparer.Ordinal))
        {
            if (principal.FindFirstValue(AtooClaims.PreferredUsername) != AtooClaims.ServiceAccountPrefix + application)
            {
                return "Jeton de service qui n'est pas celui du compte de service.";
            }
            identity.AddClaim(new Claim(AtooClaims.Kind, CallerKinds.Service));
            return null;
        }

        if (options.StaffApplications.Contains(application, StringComparer.Ordinal) && roles.Contains(KeycloakRoles.HotelStaff))
        {
            identity.AddClaim(new Claim(AtooClaims.Kind, CallerKinds.Staff));
            return null;
        }

        // Back-office : seulement la carte de départ, et seulement avec ses
        // droits recopiés (BackofficePermissionHandler).
        if (options.BackofficeApplications.Contains(application, StringComparer.Ordinal) && roles.Contains(KeycloakRoles.AtooAdmin))
        {
            identity.AddClaim(new Claim(AtooClaims.Kind, CallerKinds.Backoffice));
            return null;
        }

        // Compte de service, appli non listée : rien ici.
        return "Application ou rôle non admis ici.";
    }

    /// <summary>Rôles du realm, lus dans <c>realm_access.roles</c>. Illisible = aucun rôle.</summary>
    private static HashSet<string> RealmRoles(ClaimsPrincipal principal)
    {
        var roles = new HashSet<string>(StringComparer.Ordinal);
        var raw = principal.FindFirstValue(AtooClaims.RealmAccess);
        if (string.IsNullOrEmpty(raw))
        {
            return roles;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("roles", out var list)
                && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var role in list.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.String))
                {
                    roles.Add(role.GetString()!);
                }
            }
        }
        catch (JsonException)
        {
            // Rien à faire : aucun rôle reconnu, le jeton sera refusé.
        }
        return roles;
    }
}
