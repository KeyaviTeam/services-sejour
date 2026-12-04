using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Options;

namespace Atoo.StayServices.Api.Persistence;

/// <summary>
/// Chaîne de connexion. Section <c>ConnectionStrings</c>, clé
/// <c>StayServices</c> (variable d'environnement
/// <c>ConnectionStrings__StayServices</c>).
/// </summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "ConnectionStrings";

    public string StayServices { get; set; } = string.Empty;
}

public static class DatabaseSetup
{
    public static IServiceCollection AddStayServicesDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        // Sans base configurée, le service refuse de démarrer au lieu
        // d'échouer à la première demande d'un voyageur.
        services.AddOptions<DatabaseOptions>()
            .Bind(configuration.GetSection(DatabaseOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.StayServices),
                $"{DatabaseOptions.SectionName}:StayServices est absent.")
            .ValidateOnStart();

        services.AddDbContext<StayServicesDbContext>((provider, options) =>
            Configure(options, provider.GetRequiredService<IOptions<DatabaseOptions>>().Value.StayServices));

        return services;
    }

    /// <summary>Réglages communs au service et à l'outil de migration.</summary>
    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention();
}

/// <summary>
/// Utilisé uniquement par l'outil <c>dotnet ef</c>. Générer une migration
/// n'ouvre aucune connexion : on compare le modèle C# au dernier instantané.
/// Pour APPLIQUER les migrations, la connexion (compte sejour_flyway,
/// propriétaire des tables) vient de la variable
/// <c>ConnectionStrings__StayServices</c> ; jamais d'un fichier.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<StayServicesDbContext>
{
    public StayServicesDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<StayServicesDbContext>();
        DatabaseSetup.Configure(options,
            Environment.GetEnvironmentVariable("ConnectionStrings__StayServices") ?? "Host=localhost;Database=atoo_stay_services_design");
        return new StayServicesDbContext(options.Options);
    }
}
