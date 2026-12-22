# Atoo — service Services du séjour

Microservice C# (.NET 10) de l'écran « Mon séjour » : pendant son séjour, le
voyageur **demande** quelque chose à l'hôtel (commande en chambre, ménage et
linge, activités, assistance), la réception **traite** la demande en direct,
le voyageur **suit** son avancement, puis **note** son séjour.

- ATOO n'encaisse rien : un montant éventuel se règle à la livraison. Il est
  gardé proprement (entier, en FCFA, daté) pour la future facturation.
- Écrire à l'hôtel ne passe pas par ici : c'est la conversation du séjour, au
  service Communication. La rubrique « Message » de l'ancien backend a disparu.
- Les séjours appartiennent au service Hébergement. Ce service n'appelle
  personne : il garde une **copie** des séjours, tenue à jour par les messages
  d'arrivée et de départ (`stay.checked_in`, `stay.checked_out`). Il sait
  ainsi, seul, si la réservation est au voyageur et s'il est à l'hôtel, même
  quand Hébergement est en panne.

Contrat complet : [docs/contrat-services-sejour.md](docs/contrat-services-sejour.md).
Ce qu'il faut aux autres équipes : [docs/notes-equipes/](docs/notes-equipes/README.md).

## État

| Partie | État |
| --- | --- |
| Demandes : créer, lister, annuler (voyageur) ; lister, accepter, commencer, terminer, refuser, confier (hôtel) | fait, testé |
| Avis du séjour (voyageur), lu dans la fiche de la réservation (hôtel) | fait, testé |
| Temps réel (SignalR, `/hubs/stay-services`) | fait, testé |
| Sondes, limite de requêtes, métriques | fait, testé |
| Identité Keycloak, droits des employés par message | fait, testé |
| Séjours par message (arrivée, départ) | fait, testé |
| Nom du voyageur pour la réception | **en attente** : champ `guestName` demandé à Hébergement ; en attendant, chambre et référence |
| Demande saisie au comptoir par la réception | **plus tard** |
| Carte des services : carte de départ (ATOO), carte de l'hôtel, commande au prix de la carte | fait, testé |
| Prix annoncé par l'hôtel : accord du voyageur avant d'avancer | fait, testé |
| Lien avec la facturation (route interne `charges`, réessais, `FOLIO_CLOSED`) | fait, testé |
| Notifications au voyageur (`notification.send`, outbox) | fait, testé |

## Lancer en local

Le service tourne sur l'infra commune locale : dépôt **atoo-infra**, branche
`dev`, cloné à côté de ce dépôt, avec son `.env` copié de `.env.example`. Sa
base est `sejour`, sur le PostgreSQL commun (port 5433). Les mots de passe de
test sont lus dans ce `.env`, jamais recopiés dans ce dépôt.

```powershell
# Dans atoo-infra : l'infra commune (PostgreSQL, RabbitMQ, Keycloak).
docker compose up -d

# Ici : les secrets locaux (base, RabbitMQ), puis les tables.
dotnet tool restore
dotnet run --project tools/Atoo.StayServices.DevTools -- secrets
dotnet run --project tools/Atoo.StayServices.DevTools -- migrer

dotnet run --project src/Atoo.StayServices.Api
# → http://localhost:5081/health/live
```

Deux comptes PostgreSQL, comme pour tous les services :

- `sejour_flyway` crée et modifie les tables (migrations seulement) ;
- `sejour_app` lit et écrit, sans pouvoir changer le schéma (le service).

Relancez `secrets` si atoo-infra change ses mots de passe de test. Le service
n'a plus aucun secret de jeton : il lit les clés publiques de Keycloak.

## Outils de développement

`tools/Atoo.StayServices.DevTools` travaille avec l'infra commune locale.
**Outil de développement uniquement** : il n'est ni référencé par le service
ni copié dans l'image Docker (des tests le vérifient).

```powershell
# Un vrai jeton du Keycloak local (15 minutes), pour Postman, Bruno ou une appli.
dotnet run --project tools/Atoo.StayServices.DevTools -- jeton receptionniste

# Donner (ou retirer avec -r) ses droits à un employé de test dans l'hôtel de
# démonstration, comme le ferait le message staff.access.updated.
dotnet run --project tools/Atoo.StayServices.DevTools -- droits receptionniste

# Le voyageur de test (client.test) arrive : vrai message stay.checked_in sur
# RabbitMQ, comme l'enverra Hébergement. Chambre et nom facultatifs. La
# commande affiche la référence du séjour (nouvelle à chaque fois).
dotnet run --project tools/Atoo.StayServices.DevTools -- arrivee 305 --nom "Awa Traoré"

# Il repart : stay.checked_out. Plus de demande, l'avis reste possible.
dotnet run --project tools/Atoo.StayServices.DevTools -- depart DEMO-20261204-133120

# Un séjour complet contre le service lancé : droits, arrivée, demande,
# acceptation, départ, avis. Chaque étape affiche ok ou s'arrête net.
dotnet run --project tools/Atoo.StayServices.DevTools -- demo
```

`arrivee`, `depart` et `demo` publient avec le compte admin RabbitMQ de test
d'atoo-infra (le compte `sejour` ne peut que lire ses files).

| Rôle | Compte Keycloak | Ici |
| --- | --- | --- |
| `voyageur` | `client.test` (realm `client`) | ses demandes et son avis |
| `receptionniste` | `reception.test` | traiter les demandes (`stay.requests`), après `droits` |
| `gerant` | `gerant.test` | tout, comme propriétaire, après `droits` |
| `agent` | `admin.test` (back-office) | **rien** : refusé dès le jeton |
| `sejour` | compte de service `sejour-service` | **rien** : aucun service n'appelle celui-ci |

L'hôtel de démonstration a le même identifiant que dans les outils de la
Facturation et de Communication : `6f1d2c3b-4a5e-4f60-8a7b-9c0d1e2f3a4b`.
L'employé l'envoie dans l'en-tête `X-Establishment-Id`.

## Exploitation

- **Sondes** : `/health/live` (le processus répond, aucune dépendance) et
  `/health/ready` (la base répond ; 503 sinon). Seules routes sans jeton.
- **Limite de requêtes** : par compte vérifié, 120 par minute avec une rafale
  de 60 ; 30 par minute et par adresse IP sans jeton valide. Au-delà : 429
  `API_RATE_LIMIT_EXCEEDED` avec `Retry-After`. S'ajoute à la règle métier (5
  demandes en attente par séjour).
- **Métriques** (OpenTelemetry, exportées seulement si
  `OTEL_EXPORTER_OTLP_ENDPOINT` est défini) : `atoo.stay_requests.created`
  (par rubrique), `atoo.stay_requests.closed` (par issue),
  `atoo.stay_feedback.submitted`, `atoo.stay_services.messages` (messages
  reçus, par type et issue), `atoo.stay_services.tokens.rejected` (jetons
  refusés), plus celles d'ASP.NET Core. Aucune ne contient d'identifiant de
  personne.
- **Erreurs** : même format JSON que les autres services (`code`, `message`,
  `path`, `traceId`…). Chaque réponse porte `X-Trace-Id`, repris de l'appelant
  s'il est valide : c'est le fil à suivre dans les journaux.
- **Messages** : files `sejour.catalogue-events` (droits des employés) et
  `sejour.reservation-events` (arrivées, départs), créées par atoo-infra. Un
  message incohérent part aussitôt en file d'erreur (`….dlq`), intact ; une
  panne passagère (base indisponible) le remet en file avec un délai croissant.

## Base de données

Tables, à ce service seul : `service_request` et `stay_feedback` (le métier),
`staff_access` (copie des droits des employés, tenue à jour par le message
`staff.access.updated`), `stays` (copie des séjours : hôtel, compte du
voyageur, chambres, arrivée, départ, d'après `stay.checked_in` et
`stay.checked_out`) et `processed_messages` (messages déjà traités : un
message reçu deux fois n'agit qu'une fois). Aucune clé étrangère vers une
autre base ; hôtels, voyageurs, employés et réservations y sont désignés par
leurs identifiants publics.

Ordre des messages : un départ peut arriver avant l'arrivée (renvoi après une
panne). Le départ est définitif ; une arrivée plus ancienne qu'une autre déjà
appliquée est ignorée ; une réservation ne change jamais d'hôtel ni de
référence par message (file d'erreur).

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
17 et un vrai RabbitMQ (Testcontainers). Ils couvrent les règles de chaque
état, le cloisonnement (voyageur, employé, autre hôtel), chaque route frappée
par chaque type de porteur, les droits des employés, les messages (doublons,
messages invalides envoyés en file d'erreurs, arrivées et départs dans le
désordre), les accès simultanés, le temps réel réel (SignalR) et les jetons piégés
(signature, algorithme, émetteur, application, expiration, comptes de service).

## Configuration

| Clé (variable d'environnement) | Rôle |
| --- | --- |
| `ConnectionStrings__StayServices` | Base PostgreSQL. Obligatoire. |
| `Atoo__Keycloak__BusinessIssuer` | Realm des employés (`…/realms/business`). Obligatoire. |
| `Atoo__Keycloak__ClientIssuer` | Realm des voyageurs (`…/realms/client`). Obligatoire. |
| `Atoo__Keycloak__RequireHttpsMetadata` | `true` hors du poste de développement. |
| `Atoo__Keycloak__StaffApplications__0`, `__GuestApplications__0` | Applications acceptées (`atoo-business`, `atoo-mobile`). |
| `RabbitMq__Host`, `__Port`, `__VirtualHost`, `__UserName` | Courtier de messages (compte `sejour`). |
| `RabbitMq__Password` | Mot de passe RabbitMQ. Obligatoire, jamais dans un fichier. |
| `RabbitMq__Enabled` | `false` coupe l'écoute des messages (tests seulement). |
| `Atoo__Cors__AllowedOrigins__0` | Origine web autorisée (Atoo Business). Liste vide : aucun navigateur. |
| `Atoo__RateLimit__PermitsPerMinute`, `__Burst`, `__AnonymousPermitsPerMinute` | Limite de requêtes. |
| `Supervision__PrometheusUrl` | Prometheus, joignable seulement dans le réseau Docker. Vide : la page « Santé d'Atoo » répond 503. |
| `Supervision__LogsUrl` | Adresse de Grafana, pour le bouton « Ouvrir les journaux ». Vide : pas de bouton. |
| `Supervision__BackupInPlace` | `true` quand les sauvegardes existent : retire « Sauvegarde » des choses à faire. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Collecteur de métriques. Absent : rien n'est exporté. |

Une configuration incomplète empêche le démarrage (message clair, jamais la
valeur d'un secret).

## Sécurité : ce qui est vérifié sur chaque jeton

Comme la Facturation et Communication : jetons Keycloak RS256 seulement,
signés par l'un des deux realms (`business` pour les employés, `client` pour
les voyageurs), émetteur et expiration vérifiés, jeton d'accès
(`typ = Bearer`), application connue (`azp`), rôle `hotel-staff` ou `client`.
Les comptes de service et les agents ATOO sont refusés (401) : personne
d'autre n'a à appeler ce service.

Un employé dit pour quel hôtel il agit (`X-Establishment-Id`) ; le service
vérifie dans sa copie `staff_access` qu'il y travaille et qu'il a le droit
`stay.requests` (sinon 403 `ESTABLISHMENT_REQUIRED`,
`ESTABLISHMENT_ACCESS_DENIED` ou `INSUFFICIENT_PERMISSION`).

Fermé par défaut : toute route exige un jeton, sauf les sondes. Sur
`/hubs/stay-services` seulement (WebSocket), le jeton et l'hôtel peuvent
passer dans l'URL (`access_token`, `establishmentId`) ; les journaux du
reverse proxy ne doivent pas enregistrer ces paramètres. La connexion est
fermée quand le jeton expire.

Côté données : qui agit est lu dans le jeton, jamais dans l'URL ou le corps.
Une demande d'un autre voyageur ou d'un autre hôtel est « introuvable »,
jamais « interdite ». Les textes sont rendus tels quels : les applications les
affichent comme du texte, jamais comme du HTML.

## Déploiement (VPS, environnement dev)

Sur la branche `dev`, le `Jenkinsfile` lance les tests, publie l'image
`ghcr.io/keyaviteam/atoo-services-sejour` (tags `dev` et `dev-<commit>`) puis
relance le service dans la plateforme d'atoo-infra
(`/docker/atoo/dev/platform`, service `sejour`, profil `dotnet`).

- **Migrations** : l'image contient un bundle EF (`/app/efbundle`). Le
  conteneur `sejour-migrations` le lance à chaque déploiement avec le compte
  `sejour_flyway` ; le service ne démarre qu'après leur réussite et tourne
  avec `sejour_app`. En local, `DevTools migrer` reste le moyen habituel.
- **Configuration** : les variables du service sont posées dans
  `atoo-infra/deploy/dev/compose.yaml` (secrets dans le `.env` du VPS).
- Mode d'emploi complet : `atoo-infra/docs/deploiement-dev.md`.
