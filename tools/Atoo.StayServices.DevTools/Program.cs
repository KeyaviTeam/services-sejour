using System.Text;
using Atoo.StayServices.DevTools;

// Outils de développement du service Services du séjour, branchés sur l'infra
// commune locale (atoo-infra). Voir le README, section « Outils de développement ».
//
//   secrets                    écrit la connexion à la base et le mot de passe RabbitMQ
//   migrer                     crée ou met à jour les tables (compte sejour_flyway)
//   droits <rôle> [-r]         donne (ou retire avec -r) ses droits à un employé de test
//   jeton <rôle>               affiche un vrai jeton du Keycloak local
//   arrivee [chambre] [--nom texte]
//                              le voyageur de test arrive (message stay.checked_in)
//   depart <référence>         il repart (message stay.checked_out)
//   demo                       un séjour complet contre le service lancé en local

Console.OutputEncoding = Encoding.UTF8;

const string Usage =
    "Commandes : secrets | migrer | droits <rôle> [-r] | jeton <rôle> | arrivee [chambre] [--nom texte] | depart <référence> | demo";

var command = args.FirstOrDefault()?.ToLowerInvariant();
var roles = string.Join(", ", DevData.People.Select(p => p.Role));
if (command is not ("secrets" or "migrer" or "droits" or "jeton" or "arrivee" or "depart" or "demo"))
{
    Console.WriteLine(Usage);
    return command is null ? 0 : 1;
}

var env = DevInfra.ReadEnv();
if (env is null)
{
    return 1;
}

try
{
    switch (command)
    {
        case "secrets":
            return DevSecrets.Write(env);

        case "migrer":
            return DevInfra.Migrate(env);

        case "droits":
            var employee = args.Length > 1 ? DevData.FindPerson(args[1]) : null;
            if (employee?.Permissions is null)
            {
                Console.WriteLine("Rôle attendu : " + string.Join(", ", DevData.People.Where(p => p.Permissions is not null).Select(p => p.Role)));
                return 1;
            }
            return await DevDatabase.GrantAsync(employee, env, revoke: args.Contains("-r"));

        case "arrivee":
        {
            // « arrivee 305 --nom "Awa Traoré" » : chambre et nom facultatifs.
            var nameAt = Array.IndexOf(args, "--nom");
            var guestName = nameAt > 0 && nameAt + 1 < args.Length ? args[nameAt + 1] : null;
            var room = args.Length > 1 && args[1] != "--nom" ? args[1] : "204";
            var reference = DevMessages.NewReference();
            var guest = await DevKeycloak.SubjectAsync(DevData.FindPerson("voyageur")!, env);
            await DevMessages.CheckInAsync(reference, guest, room, guestName, env);
            Console.WriteLine($"Arrivée publiée : séjour {reference}, chambre {room}, voyageur client.test.");
            Console.WriteLine($"Départ : dotnet run --project tools/Atoo.StayServices.DevTools -- depart {reference}");
            return 0;
        }

        case "depart":
        {
            if (args.Length < 2)
            {
                Console.WriteLine("Référence attendue (affichée par « arrivee »).");
                return 1;
            }
            var guest = await DevKeycloak.SubjectAsync(DevData.FindPerson("voyageur")!, env);
            await DevMessages.CheckOutAsync(args[1], guest, env);
            Console.WriteLine($"Départ publié : séjour {args[1]} terminé.");
            return 0;
        }

        case "demo":
            return await DevDemo.RunAsync(env);

        default: // jeton
            var person = args.Length > 1 ? DevData.FindPerson(args[1]) : null;
            if (person is null)
            {
                Console.WriteLine("Rôle attendu : " + roles);
                return 1;
            }
            // Le jeton seul sur la sortie : utilisable tel quel dans un script.
            // Il expire en 15 minutes (réglage des realms d'atoo-infra).
            Console.WriteLine(await DevKeycloak.TokenAsync(person, env));
            return 0;
    }
}
catch (Exception error) when (error is InvalidOperationException or FormatException or HttpRequestException or Npgsql.NpgsqlException
    || DevDemo.IsDemoFailure(error))
{
    // Messages sans secret : noms de variables, codes d'erreur Keycloak, RabbitMQ ou PostgreSQL.
    Console.WriteLine(error.Message);
    return 1;
}
