using System.Globalization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Atoo.StayServices.Tests.Support;

/// <summary>
/// Démarre le vrai service en mémoire, avec sa vraie chaîne de sécurité,
/// et des secrets de test.
/// </summary>
public class StayServicesApiFactory : WebApplicationFactory<Program>
{
    public const string AllowedOrigin = "https://business.atoo.test";

    /// <summary>Secret injecté ; une sous-classe peut en fournir un mauvais.</summary>
    protected virtual string JwtSecret => TestTokens.Secret;

    protected virtual bool BackofficeMfaRequired => false;

    /// <summary>
    /// Limite générale de requêtes par compte. Très haute par défaut : les
    /// scénarios enchaînent des dizaines de requêtes en quelques millisecondes.
    /// Les tests de la limite elle-même la baissent.
    /// </summary>
    protected virtual int RequestsPerMinute => 100_000;

    /// <summary>
    /// Les tests de sécurité HTTP n'ouvrent aucune connexion : une adresse
    /// fictive suffit. Les tests de bout en bout fournissent un vrai
    /// PostgreSQL (voir <see cref="StayApi"/>).
    /// </summary>
    protected virtual string ConnectionString => "Host=base-non-utilisee;Database=aucune";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // « Production » : on teste le comportement réel, pas celui de
        // développement (qui affiche par exemple les traces de pile).
        builder.UseEnvironment("Production");
        builder.UseSetting("Atoo:Jwt:Secret", JwtSecret);
        builder.UseSetting("Atoo:Jwt:Issuer", TestTokens.Issuer);
        builder.UseSetting("Atoo:Jwt:BackofficeMfaRequired", BackofficeMfaRequired.ToString());
        builder.UseSetting("Atoo:Cors:AllowedOrigins:0", AllowedOrigin);
        builder.UseSetting("ConnectionStrings:StayServices", ConnectionString);
        builder.UseSetting("ReservationService:BaseUrl", "https://reservation.atoo.test");
        builder.UseSetting("Atoo:RateLimit:PermitsPerMinute", RequestsPerMinute.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("Atoo:RateLimit:Burst", RequestsPerMinute.ToString(CultureInfo.InvariantCulture));
        builder.UseSetting("Atoo:RateLimit:AnonymousPermitsPerMinute", RequestsPerMinute.ToString(CultureInfo.InvariantCulture));
    }
}
