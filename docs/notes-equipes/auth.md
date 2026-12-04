# Note : identité (Keycloak) et droits du personnel

**En bref :** le service vérifie les jetons Keycloak lui-même, avec les clés
publiques des realms. Il lui faut une permission de plus dans les droits du
personnel, `stay.requests`, et rien d'autre.

## Keycloak (atoo-infra) : déjà en place

| Qui | Realm | Application (`azp`) | Rôle |
| --- | --- | --- | --- |
| Voyageur | `client` | `atoo-mobile` | `client` |
| Employé d'hôtel | `business` | `atoo-business` | `hotel-staff` |

Tout autre jeton est refusé (401) : agents ATOO du back-office, comptes de
service. Les demandes et les avis restent entre le voyageur et son hôtel.
Si une nouvelle application doit appeler ce service, elle s'ajoute par
configuration (`Atoo__Keycloak__StaffApplications`, `…GuestApplications`).

## Droits du personnel (Hébergement) : à faire, bloquant pour l'hôtel

Le service lit les droits dans le message `staff.access.updated` (exchange
`atoo.catalogue`, file `sejour.catalogue-events`). Il faut que ce message
puisse porter la permission **`stay.requests`** : voir et traiter les
demandes des voyageurs (commandes, ménage, activités, assistance) et lire les
avis.

- À donner à : réception, gérants. Pas forcément au service d'étage : à
  décider avec les hôtels (un rôle ménage qui ne voit que les demandes
  « ménage » viendra peut-être plus tard).
- Le propriétaire (`owner: true`) l'a d'office.

## Comment vérifier

```http
GET http://localhost:5081/api/v1/stay-services/session
Authorization: Bearer <jeton>
```

La réponse dit pour qui le service vous prend (`kind` : `GUEST` ou `STAFF`,
`subject`). Puis, pour un employé :

```http
GET http://localhost:5081/api/v1/stay-services/hotel/requests
Authorization: Bearer <jeton>
X-Establishment-Id: <identifiant de l'hôtel>
```

200 avec la permission ; 403 `ESTABLISHMENT_ACCESS_DENIED` ou
`INSUFFICIENT_PERMISSION` sinon. En local, les outils de développement
donnent des jetons et des droits de test (README, « Outils de développement »).
