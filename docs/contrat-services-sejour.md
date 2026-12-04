# Contrat du service Services du séjour

Préfixe : `/api/v1/stay-services`. JSON partout. Rubriques et statuts en
majuscules (`ROOM_SERVICE`, `IN_PROGRESS`). Dates en ISO 8601 UTC.
Erreurs au format commun des services Atoo (`timestamp`, `status`, `code`,
`message`, `path`, `traceId`), avec un `code` stable (voir « Erreurs »).
Chaque réponse porte l'en-tête `X-Trace-Id`.

Jetons : Keycloak, `Authorization: Bearer …`. Voyageur : realm `client`,
application `atoo-mobile`, rôle `client`. Employé : realm `business`,
application `atoo-business`, rôle `hotel-staff`, et l'hôtel pour lequel il
agit dans l'en-tête `X-Establishment-Id`. Tout autre jeton (agent ATOO,
compte de service) : 401.

## 1. Une demande

Rubriques (`category`) : `ROOM_SERVICE` (Commande en chambre), `HOUSEKEEPING`
(Ménage et linge), `ACTIVITY` (Activités), `ASSISTANCE` (Assistance).

Statuts (`status`) :

```
PENDING ──accepter──▶ ACCEPTED ──commencer──▶ IN_PROGRESS ──terminer──▶ DONE
   │  └────────────commencer / terminer directement──────────────────────▲
   ├──refuser (raison obligatoire)──▶ DECLINED   (depuis PENDING ou ACCEPTED)
   └──annuler (voyageur)───────────▶ CANCELLED   (depuis PENDING seulement)
```

Vue du **voyageur** :

```json
{
  "publicId": "0193f7a2-…",
  "reservationReference": "ATOO-2026-000123",
  "category": "ROOM_SERVICE",
  "categoryLabel": "Commande en chambre",
  "message": "Deux bouteilles d'eau",
  "status": "ACCEPTED",
  "roomCodes": "204",
  "hotelNote": "Livré dans 20 minutes",
  "amount": 3500,
  "currency": "XOF",
  "delayMinutes": 20,
  "createdAt": "…", "acceptedAt": "…", "startedAt": null,
  "doneAt": null, "declinedAt": null, "cancelledAt": null
}
```

Vue de l'**hôtel** : la même, plus `guestName`, `assignee` (personne qui
s'en charge) et `source` (`APP` ; `DESK` viendra avec la saisie au comptoir).
`guestName` peut être `null` : il vient du message d'arrivée d'Hébergement,
qui ne l'envoie pas encore. Afficher alors la chambre (`roomCodes`) et la
référence.

`amount` : montant à régler **à la livraison**, entier en FCFA, ou `null`.

## 2. Routes du voyageur (jeton du realm `client`)

| Méthode et chemin | Rôle | Réponse |
| --- | --- | --- |
| `GET /client/stays/{reference}/requests` | Ses demandes pour ce séjour, les plus récentes d'abord | 200, liste |
| `POST /client/stays/{reference}/requests` `{category, message}` | Demander | 201, la demande |
| `POST /client/stays/{reference}/requests/{id}/cancel` | Annuler (si encore en attente) | 200, la demande |
| `GET /client/stays/{reference}/feedback` | Son avis | 200 `{rating, comment, updatedAt}`, ou **204** s'il n'en a pas |
| `PUT /client/stays/{reference}/feedback` `{rating, comment}` | Noter (remplace l'avis précédent) | 200, l'avis |

Règles :
- Demander : seulement **une fois l'arrivée enregistrée** et avant le départ
  (`STAY_NOT_IN_HOUSE` sinon). Texte de 1 à 500 caractères. 5 demandes en
  attente au plus par séjour (`TOO_MANY_PENDING_REQUESTS`).
- Noter : à partir de l'arrivée, y compris après le départ (`STAY_NOT_STARTED`
  avant). Note de 1 à 5, commentaire de 500 caractères au plus (refusé, pas
  coupé).
- Un séjour inconnu (arrivée pas encore enregistrée) ou qui n'est pas au
  voyageur reçoit **la même réponse** qu'un séjour pas commencé
  (`STAY_NOT_IN_HOUSE` pour une demande, `STAY_NOT_STARTED` pour un avis) :
  rien ne révèle qu'une référence existe chez quelqu'un d'autre.
- L'arrivée et le départ viennent des messages d'Hébergement
  (`stay.checked_in`, `stay.checked_out`) : ils prennent effet en quelques
  instants, sans appel entre services.

## 3. Routes de l'hôtel (jeton du realm `business`, permission `stay.requests`)

Chaque appel porte `X-Establishment-Id: <identifiant de l'hôtel>`. Le service
vérifie, dans sa copie des droits (message `staff.access.updated`), que
l'employé travaille dans cet hôtel et qu'il a `stay.requests` (le
propriétaire l'a d'office). Sinon 403 : `ESTABLISHMENT_REQUIRED` (en-tête
absent), `ESTABLISHMENT_ACCESS_DENIED` (pas dans cet hôtel) ou
`INSUFFICIENT_PERMISSION` (sans la permission).

| Méthode et chemin | Rôle |
| --- | --- |
| `GET /hotel/requests` | Demandes ouvertes, puis closes depuis moins de 24 h (500 au plus) |
| `GET /hotel/reservations/{reference}` | Fiche : `{requests: [...], feedback: {...} \| null}` |
| `POST /hotel/requests/{id}/accept` `{note?, amount?, delayMinutes?, assignee?}` | Accepter |
| `POST /hotel/requests/{id}/start` | En cours |
| `POST /hotel/requests/{id}/done` | Terminée |
| `POST /hotel/requests/{id}/decline` `{note}` | Refuser, **raison obligatoire** |
| `PATCH /hotel/requests/{id}` `{assignee}` | Confier à quelqu'un (`null` : personne), tant que la demande est ouverte |

Toutes répondent 200 avec la demande (vue hôtel). Une demande d'un autre
hôtel : `REQUEST_NOT_FOUND` (404).

Limites : `note` 255 caractères et `assignee` 100 (coupés au-delà),
`delayMinutes` de 0 à 1440, `amount` entier de 0 à 10 000 000.

## 4. Temps réel

SignalR sur `/hubs/stay-services`. Jeton dans l'en-tête, ou en
`?access_token=` pour un WebSocket de navigateur (accepté sur ce chemin
seulement). Un employé donne son hôtel en `X-Establishment-Id`, ou en
`?establishmentId=` depuis un navigateur. Lecture seule : les applications
n'envoient rien sur ce canal. La connexion se ferme quand le jeton expire :
l'application se reconnecte avec un jeton neuf.

Un seul événement, `ServiceRequestUpdated` :

```json
{ "change": "ACCEPTED", "request": { …vue du destinataire… } }
```

`change` : `CREATED`, `ACCEPTED`, `STARTED`, `DONE`, `DECLINED`, `CANCELLED`,
`ASSIGNED`.

| Qui | Reçoit |
| --- | --- |
| Voyageur | Ses demandes, sur tous ses appareils (vue voyageur). Pas `ASSIGNED`. |
| Employé avec `stay.requests` | Les demandes de **son** hôtel (vue hôtel). |
| Autres | Connexion refusée (401 ou 403). |

Une notification peut se perdre (appli fermée) : à l'ouverture, les
applications relisent l'état par l'API.

## 5. Erreurs

| `code` | HTTP | Quand |
| --- | --- | --- |
| `INVALID_REQUEST` | 400 | Corps absent, référence hors format |
| `INVALID_CATEGORY` | 400 | Rubrique inconnue (dont `MESSAGE`) |
| `REQUEST_EMPTY` | 400 | Texte vide |
| `REQUEST_TOO_LONG` | 400 | Texte de plus de 500 caractères |
| `INVALID_AMOUNT` | 400 | Montant négatif, décimal ou démesuré |
| `INVALID_DELAY` | 400 | Délai hors de la journée |
| `DECLINE_REASON_REQUIRED` | 400 | Refus sans raison |
| `INVALID_RATING` | 400 | Note absente ou hors de 1 à 5 |
| `COMMENT_TOO_LONG` | 400 | Commentaire de plus de 500 caractères |
| `REQUEST_NOT_FOUND` | 404 | Demande inexistante, d'un autre voyageur ou d'un autre hôtel |
| `STAY_NOT_IN_HOUSE` | 409 | Demande avant l'arrivée ou après le départ (ou séjour d'un autre) |
| `STAY_NOT_STARTED` | 409 | Avis avant l'arrivée (ou séjour d'un autre) |
| `REQUEST_STATUS_CONFLICT` | 409 | Action impossible dans l'état actuel (déjà acceptée par un collègue, déjà annulée…) |
| `TOO_MANY_PENDING_REQUESTS` | 429 | 5 demandes déjà en attente |
| `API_RATE_LIMIT_EXCEEDED` | 429 | Limite générale de requêtes (avec `Retry-After`) |

S'y ajoutent les refus d'accès communs : `TOKEN_INVALID` (401, jeton absent,
expiré ou non admis), `FORBIDDEN_ACTOR_TYPE` (403, un voyageur sur une route
de l'hôtel ou un employé sur une route du voyageur) et les trois 403 de la
section 3.

Le `message` de l'erreur est en français et peut être montré tel quel.
