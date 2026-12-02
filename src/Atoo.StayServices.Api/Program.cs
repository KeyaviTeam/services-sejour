using Atoo.StayServices.Api.Common;
using Atoo.StayServices.Api.Diagnostics;
using Atoo.StayServices.Api.Endpoints;
using Atoo.StayServices.Api.Operations;
using Atoo.StayServices.Api.Persistence;
using Atoo.StayServices.Api.Security;

// Service « Services du séjour » d'Atoo : demandes du voyageur installé
// (commande en chambre, ménage, activités, assistance), traitées par l'hôtel
// en temps réel, et avis sur le séjour. Voir README.md.

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(kestrel =>
{
    // « Server: Kestrel » n'apprend rien aux clients et renseigne un attaquant.
    kestrel.AddServerHeader = false;

    // Le service n'échange que de petits JSON (une demande fait 500
    // caractères au plus). Une limite basse coupe court aux corps énormes
    // envoyés pour saturer.
    kestrel.Limits.MaxRequestBodySize = 16 * 1024;
});

// Erreurs au format standard RFC 7807 (application/problem+json), lisible
// par n'importe quel langage, et jamais de trace de pile hors développement.
builder.Services.AddProblemDetails();
builder.Services.AddAtooAuthentication(builder.Configuration);
builder.Services.AddAtooCors(builder.Configuration);
builder.Services.AddStayServicesDatabase(builder.Configuration);
builder.Services.AddStayServices(builder.Configuration);
builder.Services.AddOperations(builder.Configuration);

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseCors();
app.UseAuthentication();
// Entre les deux : le compte est déjà lu dans le jeton vérifié (quota par
// compte), et les requêtes sans jeton valide sont freinées AVANT d'être refusées.
app.UseRateLimiter();
app.UseAuthorization();

// Sondes pour Docker et le reverse proxy : seules routes sans jeton.
app.MapHealthProbes();
app.MapSessionEndpoints();
app.MapStayServiceEndpoints();
app.MapStayServicesHub();

app.Run();

/// <summary>Point d'entrée, rendu visible aux tests d'intégration.</summary>
public partial class Program;
