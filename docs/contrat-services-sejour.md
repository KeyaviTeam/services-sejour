# Contrat du service Services du séjour

Préfixe : `/api/v1/stay-services`. JSON partout. Rubriques et statuts en
majuscules (`ROOM_SERVICE`, `IN_PROGRESS`). Dates en ISO 8601 UTC.
Erreurs au format commun des services Atoo (`timestamp`, `status`, `code`,
`message`, `path`, `traceId`), avec un `code` stable (voir « Erreurs »).
Chaque réponse porte l'en-tête `X-Trace-Id`.

Jetons : Keycloak, `Authorization: Bearer …`. Voyageur : realm `client`,
application `atoo-mobile`, rôle `client`. Employé : realm `business`,
application `atoo-business`, rôle `hotel-staff`, et l'hôtel pour lequel il
agit dans l'en-tête `X-Establishment-Id`. Équipe ATOO : realm `business`,
application `atoo-backoffice`, rôle `atoo-admin` — **seulement** la carte de
départ (section 6), les avis (section 7) et la santé (section 9) ; ailleurs 403. Un compte de service n'entre que s'il est
listé dans `Atoo:Keycloak:ServiceApplications`, et seulement sur les routes
internes (section 8) ; tout autre : 401.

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
| `GET /client/stays/{reference}/feedback` | Son avis | 200 `{rating, tags, comment, updatedAt}`, ou **204** s'il n'en a pas |
| `PUT /client/stays/{reference}/feedback` `{rating, tags?, comment}` | Noter (remplace l'avis précédent) | 200, l'avis |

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
- Heure de départ passée (`stay.departure_passed`) ou départ enregistré
  (`stay.checked_out`) : le séjour est fini pour le voyageur
  (`STAY_NOT_IN_HOUSE` pour une demande, une commande ou la carte ; l'avis
  reste possible). Ses demandes encore ouvertes (en attente, acceptées, en
  cours) passent à `CANCELLED`, annoncées en direct (`ServiceRequestUpdated`,
  changement `Cancelled`) ; les demandes terminées ou refusées ne bougent
  pas. Une prolongation (`stay.extended`) rouvre le séjour jusqu'à la
  nouvelle heure de départ, sauf après un départ enregistré (définitif).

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
| `GET /hotel/reservations/{reference}` | Fiche : `{requests: [...], feedback: null}`. L'avis du voyageur n'est jamais envoyé à l'hôtel : il se lit dans le back-office (§ 7). `feedback` reste, toujours `null`, le temps que Business ne le lise plus |
| `POST /hotel/requests/{id}/accept` `{note?, amount?, delayMinutes?, assignee?}` | Accepter |
| `POST /hotel/requests/{id}/start` | En cours |
| `POST /hotel/requests/{id}/done` | Terminée |
| `POST /hotel/requests/{id}/decline` `{note}` | Refuser, **raison obligatoire** |
| `PATCH /hotel/requests/{id}` `{assignee}` | Confier à quelqu'un (`null` : personne), tant que la demande est ouverte |

Toutes répondent 200 avec la demande (vue hôtel). Une demande d'un autre
hôtel : `REQUEST_NOT_FOUND` (404).

Limites : `note` 255 caractères et `assignee` 100 (coupés au-delà),
`delayMinutes` de 0 à 1440, `amount` entier de 0 à 10 000 000.

## 3 bis. Carte des services

### Une commande sur la carte

Le voyageur commande sur la carte de l'hôtel au lieu d'écrire un texte. La
demande garde alors `origin: "MENU"` et ses lignes, **au prix du moment de la
commande** (changer la carte ensuite ne les touche pas) :

```json
{
  "origin": "MENU",
  "lines": [{ "menuItemId": "…", "name": "Petit-déjeuner continental", "unitPrice": 5000, "quantity": 2, "total": 10000 }],
  "guestNote": "Vers 8 h, café sans sucre",
  "requestedFor": null,
  "message": "Petit-déjeuner continental ×2",
  "amount": 10000,
  "awaitingGuestApproval": false,
  "billed": false
}
```

`unitPrice` : `0` si offert, `null` si « sur demande ». `message` reste rempli
(résumé) pour les applications qui ne lisent pas les lignes. Vue hôtel : en
plus `billingStatus` (`NONE`, `PENDING`, `BILLED`, `FOLIO_CLOSED`,
`NOT_BILLED`) ; vue voyageur : `billed` (vrai quand le montant est sur la
facture).

**Rien sur la facture sans l'accord du voyageur.** Un montant vient soit de
la carte (vu avant de commander ; la réception ne le change pas :
`PRICE_FIXED_BY_MENU`), soit de l'hôtel en acceptant (demande libre ou service
« sur demande ») : la demande passe alors à `awaitingGuestApproval: true`, et
ni `start` ni `done` ne passent (`AWAITING_GUEST_APPROVAL`) avant que le
voyageur confirme (`approve`) ou annule (`cancel`, permis dans ce cas).
Un montant à 0 vaut « rien à payer ».

**Facture du séjour.** À `done`, une demande avec un montant > 0 part à la
facturation (route interne `charges`, compte de service `sejour-service`,
`sourceId` = identifiant de la demande : sûr à répéter), en arrière-plan,
réessayée de 30 s à 1 h jusqu'à réussir. `FOLIO_CLOSED` : séjour déjà facturé,
la réception ajoute le montant à la main ; `STAY_CANCELLED` : abandonné.

**Notifications.** À chaque étape (acceptée, prix annoncé, en cours, faite,
refusée), une commande `notification.send` (PUSH, modèle `free`) est écrite
dans la même transaction (outbox) puis publiée sur `atoo.commands`.

### Routes du voyageur

| Méthode et chemin | Rôle | Réponse |
| --- | --- | --- |
| `GET /client/stays/{reference}/menu` | La carte de son hôtel, services visibles seulement, par rubrique | 200 `[{section, category, items:[{id, name, description, priceKind, price, delayMinutes, onBooking, availableFrom, availableTo, availableNow, maxQuantity}]}]` |
| `POST /client/stays/{reference}/orders` `{items:[{menuItemId, quantity}], note?, requestedFor?, expectedTotal}` | Commander | 201, la demande |
| `POST /client/stays/{reference}/requests/{id}/approve` | Accepter le prix annoncé par l'hôtel | 200, la demande |

Règles d'une commande : 1 à 20 services, chacun une fois, quantité de 1 à son
maximum, **une seule rubrique** (l'appli envoie une commande par rubrique),
services visibles et commandables à cette heure (heure de l'hôtel = GMT).
**Jamais de prix dans le corps** : il est lu dans la carte. `expectedTotal` :
le total montré (`null` si un service est sur demande) ; différent de la carte
à jour → `MENU_CHANGED`. Un service « sur réservation » exige `requestedFor`,
au moins 15 minutes et au plus 30 jours à l'avance. Mêmes règles de séjour et
de limite de demandes en attente que `POST /requests`.

### Routes de l'hôtel

| Méthode et chemin | Permission | Rôle |
| --- | --- | --- |
| `GET /hotel/menu` | `tarifs.view` | Toute la carte (avec `price`, `suggestedPrice`, `visible`, `fromTemplate`) ; la première fois, copie la carte de départ |
| `POST /hotel/menu/items` | `tarifs.update` | Ajouter un service (201) |
| `PUT /hotel/menu/items/{id}` | `tarifs.update` | Changer un service |
| `DELETE /hotel/menu/items/{id}` | `tarifs.update` | Retirer (204) ; les demandes passées gardent leurs lignes |
| `PUT /hotel/menu/order` `{ids}` | `tarifs.update` | Ranger (chaque service une fois) |

Corps d'un service : `{section, category, name, description?, priceKind
(FIXED|FREE|ON_REQUEST), price?, delayMinutes?, onBooking?, availableFrom?,
availableTo? (HH:mm), maxQuantity? (1–20, 10 par défaut), team?, offered?}`.
Un service à prix fixe sans `price` reste caché (copie de la carte de départ :
le prix conseillé est montré à l'hôtel dans `suggestedPrice`). Limites :
rubrique 40, nom 60, précision 120, équipe 60 caractères ; 200 services.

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
`ASSIGNED`, `APPROVED` (prix confirmé par le voyageur), `BILLED` (montant passé
ou refusé par la facturation).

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
| `INVALID_TAG` | 400 | Point coché inconnu, ou plus de 6 points |
| `REQUEST_NOT_FOUND` | 404 | Demande inexistante, d'un autre voyageur ou d'un autre hôtel |
| `STAY_NOT_IN_HOUSE` | 409 | Demande avant l'arrivée ou après le départ (ou séjour d'un autre) |
| `STAY_NOT_STARTED` | 409 | Avis avant l'arrivée (ou séjour d'un autre) |
| `REQUEST_STATUS_CONFLICT` | 409 | Action impossible dans l'état actuel (déjà acceptée par un collègue, déjà annulée…) |
| `INVALID_MENU_ITEM` | 400 | Service de la carte mal rempli (nom, rubrique, horaires, ordre) |
| `INVALID_ORDER` | 400 | Commande vide, doublon, quantité hors limites, rubriques mêlées |
| `INVALID_BOOKING_TIME` | 400 | Heure de réservation absente, trop proche ou trop lointaine |
| `MENU_ITEM_NOT_FOUND` | 404 | Service inconnu de cette carte (ou d'un autre hôtel) |
| `MENU_FULL` | 409 | 200 services déjà sur la carte |
| `ITEM_UNAVAILABLE` | 409 | Service plus proposé, d'un autre hôtel, ou hors de ses horaires |
| `MENU_CHANGED` | 409 | Le total a changé depuis l'ouverture de la carte |
| `PRICE_FIXED_BY_MENU` | 409 | La réception tente de changer un prix de la carte |
| `AWAITING_GUEST_APPROVAL` | 409 | Le voyageur n'a pas encore confirmé le prix annoncé |
| `NOTHING_TO_APPROVE` | 409 | Aucun prix n'attend l'accord du voyageur |
| `TOO_MANY_PENDING_REQUESTS` | 429 | 5 demandes déjà en attente |
| `API_RATE_LIMIT_EXCEEDED` | 429 | Limite générale de requêtes (avec `Retry-After`) |
| `MEASURES_UNAVAILABLE` | 503 | Prometheus arrêté, absent, ou sans mesure récente |

S'y ajoutent les refus d'accès communs : `TOKEN_INVALID` (401, jeton absent,
expiré ou non admis), `FORBIDDEN_ACTOR_TYPE` (403, un voyageur sur une route
de l'hôtel ou un employé sur une route du voyageur) et les trois 403 de la
section 3.

Le `message` de l'erreur est en français et peut être montré tel quel.

## 6. Carte de départ (back-office ATOO)

Jeton de l'équipe ATOO (application `atoo-backoffice`, rôle `atoo-admin`) et
permission `platform.settings.manage`, lue dans la copie locale des droits
(message `backoffice.access.updated`, file `sejour.catalogue-events`). Sans
ligne de droits, droits retirés ou permission absente : 403.

| Méthode et chemin | Rôle |
| --- | --- |
| `GET /backoffice/menu-template` | La carte de départ |
| `POST /backoffice/menu-template/items` | Ajouter (même corps que l'hôtel ; `price` = prix conseillé, `offered` = activé d'office) |
| `PUT /backoffice/menu-template/items/{id}` | Changer |
| `DELETE /backoffice/menu-template/items/{id}` | Retirer (204) |
| `PUT /backoffice/menu-template/order` `{ids}` | Ranger |

Elle est copiée chez un hôtel **une seule fois**, à la première ouverture de
sa carte ; la changer ensuite ne touche pas les cartes déjà copiées.

## 7. Avis des voyageurs (back-office ATOO)

Les avis vont à l'équipe ATOO, pas à l'hôtel. Même jeton qu'au § 6, permission
`platform.reservations.read`. Sans ligne de droits, droits retirés ou
permission absente : 403.

| Méthode et chemin | Rôle |
| --- | --- |
| `GET /backoffice/reviews?days=30&establishmentId={uuid}&limit=50&cursor=…` | **À utiliser.** Les avis de la période en pages, format StayReview v1 (atoo-contracts) |
| `GET /backoffice/feedback?days=30&establishmentId={uuid}` | Ancienne forme, gardée tant que le back-office en ligne la lit : le plus récent d'abord (1 000 au plus) |

`days` va de 1 à 365 (30 par défaut) et porte sur la date du dernier envoi de
l'avis ; `establishmentId` est facultatif. Chaque avis : `reference`,
`establishmentId`, `rating` (1 à 5), `comment` (les points cochés puis le mot
du voyageur, ou `null`), `createdAt`, `updatedAt`, et ce que le service sait du
séjour : `guestName`, `rooms`, `checkedInAt`, `checkOut` (vides si Hébergement
ne les a pas envoyés), `presence` (`IN_HOUSE` ou `DEPARTED`).

`/backoffice/reviews` rend `{items, nextCursor, total}`. `limit` va de 1 à
1 000 (50 par défaut) ; `nextCursor` est opaque, à renvoyer tel quel dans
`cursor`, `null` à la dernière page. Chaque avis :
`{id, rating, tags, comment, moment, createdAt, updatedAt, reservation: {reference, checkedInAt, checkOut, rooms, presence}, establishment: {id}, guest: {displayName}}`.
`tags` : codes des points cochés (`accueil`, `proprete`, `confort`, `calme`,
`emplacement`, `rapport_qualite_prix`, `bruit`, `equipements`, `attente`,
`prix`), le libellé est choisi par le front. `comment` : le mot du voyageur
seul. `moment` : `DURING` ou `AFTER` (dernier envoi avant ou après le départ).
Un champ peut s'ajouter dans un groupe : un front ignore ce qu'il ne connaît pas.

## 8. Réceptionniste virtuel (route interne, service Communication)

Routes sous `/api/v1/internal/stay-services`, bloquées par la passerelle :
appelées seulement sur le réseau des services, avec le jeton du compte de
service `communication-service` (client_credentials, realm `business`).
Le nom du compte (`preferred_username`) doit être
`service-account-communication-service`. Ce compte n'ouvre aucune route du
voyageur ni de l'hôtel (403).

| Route | Rôle |
| --- | --- |
| `GET /establishments/{id}/menu` | La carte telle que le voyageur la verrait (services offerts et visibles) : `[{ category, name, description, priceKind, price, availableFrom, availableTo }]`. `category` est la rubrique affichée. Rien n'est créé pour un hôtel qui n'a jamais ouvert sa carte (liste vide). |
| `POST /stays/{reference}/requests` `{ sourceId, guestId, category, message }` | Demande prise au téléphone, au nom du voyageur `guestId`. Mêmes règles qu'une demande écrite (séjour à lui, installé, 500 caractères, limite des demandes en attente). `201` créée ; `200` si `sourceId` a déjà servi pour ce même voyageur et ce séjour (renvoi, aucun doublon) ; `400 INVALID_REQUEST` s'il a servi ailleurs. |

La réception voit la demande dans sa liste comme les autres, et la traite.

## 9. Santé d'Atoo (back-office ATOO)

Permission `platform.settings.manage`. Lecture seule. Schémas :
`atoo-contracts/openapi/sante.yaml`.

| Route | Réponse | Gardée en mémoire |
| --- | --- | --- |
| `GET /api/v1/stay-services/backoffice/health/overview` | État des neuf services, causes, serveur, base, messages, redémarrages, minute par minute sur une heure | 15 s |
| `GET …/health/services/{code}?period=1h\|24h\|7d` | Courbe d'un service, connexions, mémoire | 30 s |
| `GET …/health/watch` | Ce qui va casser, 15 derniers jours, incidents | 10 min |

- Le service interroge Prometheus avec des requêtes écrites dans le code : rien
  de ce que l'appelant envoie n'entre dans une requête.
- Il renvoie des codes et des nombres ; les phrases sont écrites par l'appli.
- `null` veut dire « pas mesuré », jamais zéro.
- États : `UNKNOWN`, `OK`, `SLOW` (une demande sur 20 dépasse 1 s, 20 demandes au
  moins en 5 min), `ERRORS` (plus de 5 % et 5 erreurs au moins), `DOWN`.
- Si Services du séjour est lui-même arrêté, la page ne répond plus et le dit ;
  Grafana reste accessible.
