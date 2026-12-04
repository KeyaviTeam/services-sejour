# Note à Atoo Business (web)

**En bref :** les écrans des services du séjour gardent leurs données ; les
routes changent d'adresse et le temps réel passe par SignalR.

## À faire

0. **Jeton et hôtel** : le jeton Keycloak d'Atoo Business (realm `business`,
   rôle `hotel-staff`) et, sur **chaque** appel, l'en-tête
   `X-Establishment-Id: <hôtel sélectionné>`. Pour SignalR (pas d'en-tête
   possible sur un WebSocket) : `/hubs/stay-services?establishmentId=<hôtel>`.
   Changer d'hôtel = refaire la connexion temps réel. La connexion se ferme
   aussi quand le jeton expire : se reconnecter avec le jeton rafraîchi.
1. **Routes** (`src/shared/atoo/staff.ts`), préfixe
   `<adresse du service>/api/v1/stay-services/hotel` :

   | Avant (`/saas`) | Maintenant |
   | --- | --- |
   | `GET /service-requests` | `GET /hotel/requests` |
   | `GET /service-requests/reservations/{ref}` | `GET /hotel/reservations/{ref}` → `{requests, feedback}` |
   | `POST /service-requests/{id}/accept` | `POST /hotel/requests/{id}/accept` (même corps) |
   | `POST /service-requests/{id}/start` | `POST /hotel/requests/{id}/start` |
   | `POST /service-requests/{id}/done` | `POST /hotel/requests/{id}/done` |
   | `POST /service-requests/{id}/decline` | `POST /hotel/requests/{id}/decline` (`note` obligatoire) |
   | `PATCH /service-requests/{id}` | `PATCH /hotel/requests/{id}` (`{assignee}`) |
   | `POST /service-requests` (saisie au comptoir) | **pas encore** (plus tard) |

   Les réponses gardent la forme de `ServiceRequest` (même champs). `source`
   vaut toujours `APP` pour l'instant. **`guestName` peut être `null`** tant
   qu'Hébergement ne l'envoie pas : afficher la chambre (`roomCodes`) et la
   référence à la place.
2. **Retirer `MESSAGE`** de `ServiceCategory` : il n'existe plus.
3. **Temps réel** : `@microsoft/signalr` sur `/hubs/stay-services`, événement
   `ServiceRequestUpdated` `{change, request}`. `CREATED` = nouvelle demande à
   signaler (son, badge). Tous les employés connectés de l'hôtel avec
   `stay.requests` le reçoivent, y compris celui qui a fait l'action.
4. **Montant** : entier en FCFA (pas de centimes), 10 000 000 au plus.
5. **CORS** : donnez-nous l'adresse exacte d'Atoo Business pour chaque
   environnement.

## À savoir

- La liste montre les demandes ouvertes, puis celles closes depuis moins de
  24 h. L'historique complet d'un séjour est dans la fiche de la réservation.
- Deux collègues qui acceptent la même demande au même instant : l'un réussit,
  l'autre reçoit `REQUEST_STATUS_CONFLICT` (409). Relire la liste et le dire
  (« déjà prise en charge par un collègue »).
- Afficher les textes du voyageur **comme du texte**, jamais comme du HTML.
