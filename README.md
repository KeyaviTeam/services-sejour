# Atoo — service Services du séjour

Microservice C# (.NET 10) de l'écran « Mon séjour » : pendant son séjour, le
voyageur **demande** quelque chose à l'hôtel (commande en chambre, ménage et
linge, activités, assistance), la réception **traite** la demande en direct,
le voyageur **suit** son avancement, puis **note** son séjour.

- ATOO n'encaisse rien : un montant éventuel se règle à la livraison. Il est
  gardé proprement (entier, en FCFA, daté) pour la future facturation.
- Écrire à l'hôtel ne passe pas par ici : c'est la conversation du séjour, au
  service Communication. La rubrique « Message » de l'ancien backend a disparu.
- Les réservations appartiennent au service Réservation. Ce service lui
  demande, **à la création** d'une demande ou d'un avis, si la réservation est
  bien au voyageur et s'il est arrivé. Le reste (lister, traiter, annuler)
  marche même si le service Réservation est en panne.

Contrat complet : [docs/contrat-services-sejour.md](docs/contrat-services-sejour.md).
Ce qu'il faut aux autres équipes : [docs/notes-equipes/](docs/notes-equipes/README.md).

## État

| Partie | État |
| --- | --- |
| Demandes : créer, lister, annuler (voyageur) ; lister, accepter, commencer, terminer, refuser, confier (hôtel) | fait, testé |
| Avis du séjour (voyageur), lu dans la fiche de la réservation (hôtel) | fait, testé |
| Temps réel (SignalR, `/hubs/stay-services`) | fait, testé |
| Sondes, limite de requêtes, métriques | fait, testé |
| Demande saisie au comptoir par la réception | **en attente** d'un endpoint de service à service chez Réservation |
| Lien avec la facturation | **à concevoir** avec le service Facturation |

## Lancer en local

```powershell
# Base locale (PostgreSQL 17 dans Docker, port 5434).
docker compose up -d

# Créer ou mettre à jour les tables.
dotnet tool restore
dotnet ef database update --project src/Atoo.StayServices.Api --connection "Host=localhost;Port=5434;Database=atoo_stay_services;Username=atoo_stay_services;Password=local-uniquement"

# Une seule fois : le même secret que JWT_SECRET du backend Spring local.
dotnet user-secrets set "Atoo:Jwt:Secret" "<secret de développement>" --project src/Atoo.StayServices.Api

dotnet run --project src/Atoo.StayServices.Api
# → http://localhost:5081/health/live
```

Ce service a **son propre** coffre de secrets locaux : il ne voit pas ceux du
service Communication (clés LiveKit…). Pour tester les deux ensemble, mettez le
même secret JWT dans les deux.

## Tester en local sans Spring

`tools/Atoo.StayServices.DevTools` joue le rôle des services Auth et
Réservation sur le poste du développeur. **Outil de développement
uniquement** : il n'est ni référencé par le service ni copié dans l'image
Docker (des tests le vérifient).

```powershell
# Une seule fois : un secret JWT provisoire, tiré au hasard, jamais affiché.
dotnet run --project tools/Atoo.StayServices.DevTools -- secret

# Terminal 1 : le faux service Réservation (127.0.0.1:8090 seulement).
dotnet run --project tools/Atoo.StayServices.DevTools -- reservation

# Terminal 2 : le service, branché sur ce faux service Réservation.
dotnet run --project src/Atoo.StayServices.Api --launch-profile sans-spring

# Terminal 3 : le scénario complet, étape par étape (rejouable).
dotnet run --project tools/Atoo.StayServices.DevTools -- demo
```

La démo fait commander Awa, accepter puis livrer la réception (avec montant et
délai), vérifie chaque événement temps réel, fait noter le séjour, puis
contrôle le cloisonnement.

`dotnet run --project tools/Atoo.StayServices.DevTools -- jeton <rôle>`
affiche un jeton valable 8 h, pour Postman, Bruno ou une appli en cours.

| Rôle | Qui | Peut |
| --- | --- | --- |
| `voyageur` | Awa Traoré | `DEMO-SEJOUR` (arrivée enregistrée), `DEMO-FUTUR` (pas encore arrivée), `DEMO-PARTI` (partie) |
| `voyageur2` | Jean Kouadio | `DEMO-AUTRE` |
| `receptionniste` | Koffi | traiter les demandes (`stay.requests`) |
| `gerant` | Mme Bamba (propriétaire) | tout, comme propriétaire |
| `menage` | service d'étage | **rien ici** (pas de `stay.requests`) |
| `agent` | support ATOO | **rien ici** |

Mêmes identifiants (hôtel, personnes) que dans les outils du service
Communication.

## Exploitation

- **Sondes** : `/health/live` (le processus répond, aucune dépendance) et
  `/health/ready` (la base répond ; 503 sinon). Seules routes sans jeton.
- **Limite de requêtes** : par compte vérifié, 120 par minute avec une rafale
  de 60 ; 30 par minute et par adresse IP sans jeton valide. Au-delà : 429
  `TOO_MANY_REQUESTS` avec `Retry-After`. S'ajoute à la règle métier (5
  demandes en attente par séjour).
- **Métriques** (OpenTelemetry, exportées seulement si
  `OTEL_EXPORTER_OTLP_ENDPOINT` est défini) : `atoo.stay_requests.created`
  (par rubrique), `atoo.stay_requests.closed` (par issue),
  `atoo.stay_feedback.submitted`, `atoo.reservation_service.failures`, plus
  celles d'ASP.NET Core. Aucune ne contient d'identifiant de personne.

## Base de données

Deux tables, à ce service seul : `service_request` et `stay_feedback`. Aucune
clé étrangère vers une autre base ; hôtels, voyageurs, employés et
réservations y sont désignés par leurs identifiants publics.

Ce que la base garantit elle-même : un seul avis par séjour (index unique),
note de 1 à 5 et montant jamais négatif (contraintes), et aucune écriture sur
une version périmée (colonne `xmin` : deux réceptionnistes qui agissent au même
instant ne s'écrasent pas ; le second est rejoué et reçoit
`REQUEST_STATUS_CONFLICT`).

Migrations : `dotnet ef migrations add <Nom> --project src/Atoo.StayServices.Api --output-dir Persistence/Migrations`.
Relire le SQL produit avant de l'appliquer.

## Tests

```powershell
dotnet test
```

Docker doit tourner : les tests de bout en bout démarrent un vrai PostgreSQL
17 (Testcontainers). Ils couvrent les règles de chaque état, le cloisonnement
(voyageur, hôtel, ATOO), chaque route frappée par chaque type de porteur, les
accès simultanés, la panne du service Réservation, le temps réel réel
(SignalR) et les jetons piégés (signature, algorithme, expiration, type).

## Configuration

| Clé (variable d'environnement) | Rôle |
| --- | --- |
| `ConnectionStrings__StayServices` | Base PostgreSQL. Obligatoire. |
| `Atoo__Jwt__Secret` | Secret HS256 partagé avec Spring, 32 octets minimum. Obligatoire, jamais dans un fichier. |
| `Atoo__Jwt__Issuer` | Émetteur attendu (`atoo-backend`). |
| `Atoo__Jwt__BackofficeMfaRequired` | Exiger le second facteur des agents ATOO, comme Spring. |
| `Atoo__Cors__AllowedOrigins__0` | Origine web autorisée (Atoo Business). Liste vide : aucun navigateur. |
| `ReservationService__BaseUrl` | Adresse interne du service Réservation. Obligatoire. |
| `ReservationService__StayPath` | Chemin de lecture d'une réservation (`{reference}`). |
| `ReservationService__InHouseStatuses__0` | Statut « arrivée enregistrée » (défaut `CHECKED_IN`). |
| `ReservationService__DepartedStatuses__0` | Statut « départ enregistré » (défaut `CHECKED_OUT`). |
| `ReservationService__TimeoutSeconds` | Délai d'attente, 1 à 30 s (défaut 5). |
| `Atoo__RateLimit__PermitsPerMinute`, `__Burst`, `__AnonymousPermitsPerMinute` | Limite de requêtes. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Collecteur de métriques. Absent : rien n'est exporté. |

Une configuration incomplète empêche le démarrage (message clair, jamais la
valeur d'un secret).

## Sécurité : ce qui est vérifié sur chaque jeton

Comme le service Communication, aligné sur `JwtService.parseAny` de Spring :
HS256 uniquement, émetteur, expiration obligatoire (30 s de tolérance), jeton
d'accès seulement (`tokenType = ACCESS`), `principalType` connu, `sub` UUID.
Fermé par défaut : toute route exige un jeton, sauf les sondes. Le jeton n'est
accepté dans l'URL que sur `/hubs/stay-services` (WebSocket) ; les journaux du
reverse proxy ne doivent pas enregistrer ces paramètres.

Côté données : qui agit est lu dans le jeton, jamais dans l'URL ou le corps.
Une demande d'un autre voyageur ou d'un autre hôtel est « introuvable »,
jamais « interdite ». Les textes sont rendus tels quels : les applications les
affichent comme du texte, jamais comme du HTML.
