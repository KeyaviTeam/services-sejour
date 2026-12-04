# Note à l'application client (mobile)

**En bref :** les routes sont les mêmes qu'avant ; seuls l'adresse, le
temps réel et la rubrique « Message » changent.

## À faire

1. **Adresse.** `src/features/stayServices/api.ts` : le préfixe
   `${API_V1}/client/stays/{reference}` devient
   `<adresse du service>/api/v1/stay-services/client/stays/{reference}`.
   Mêmes chemins (`/requests`, `/requests/{id}/cancel`, `/feedback`), mêmes
   corps, mêmes réponses (champs `publicId`, `roomCodes`… inchangés).
2. **Retirer la rubrique `MESSAGE`** de `ServiceCategory`
   (`types.ts`) et de `SERVICE_META` (`ServiceRequestSheet.tsx`). Écrire à
   l'hôtel, c'est la conversation du séjour (service Communication). Une
   demande `MESSAGE` est refusée (`INVALID_CATEGORY`).
3. **Temps réel.** `useStayServices.ts` écoute aujourd'hui l'ancien canal
   (`aggregate === 'SERVICE_REQUEST'`). Le remplacer par SignalR
   (`@microsoft/signalr`) sur `/hubs/stay-services`, événement
   `ServiceRequestUpdated` :

   ```json
   { "change": "ACCEPTED", "request": { …la demande… } }
   ```

   Les annonces actuelles se reportent ainsi : `ACCEPTED`, `STARTED`, `DONE`,
   `DECLINED` (mêmes textes). La demande est dans l'événement : plus besoin de
   tout relire. Garder la relecture toutes les 15 s tant qu'une demande est
   ouverte (filet de sécurité si le réseau coupe).
4. **Avis absent** : `GET /feedback` répond **204** sans corps. `getStayFeedback`
   doit le traiter comme « pas encore d'avis ».
5. **Nouveau champ** `delayMinutes` (délai annoncé par l'hôtel) : à afficher
   si vous le souhaitez (« dans 20 min »).
6. **Jeton** : le jeton Keycloak de l'appli (realm `client`, application
   `atoo-mobile`), dans `Authorization: Bearer …`. La connexion temps réel se
   ferme quand il expire : se reconnecter avec le jeton rafraîchi
   (`accessTokenFactory` de SignalR).

## Erreurs à traiter

| `code` | Message à montrer |
| --- | --- |
| `STAY_NOT_IN_HOUSE` | le message de l'erreur (« Les services de l'hôtel s'ouvrent une fois votre arrivée enregistrée… »). Aussi juste après l'arrivée, le temps que le message d'Hébergement soit traité : proposer de réessayer |
| `TOO_MANY_PENDING_REQUESTS` | le message (« patientez un instant ou appelez la réception ») |
| `REQUEST_STATUS_CONFLICT` | à l'annulation : « l'hôtel a déjà pris votre demande en charge », puis relire |
| `STAY_NOT_STARTED` | sur l'écran d'avis, avant l'arrivée |

Tous les messages d'erreur (champ `message`) sont en français et peuvent être montrés tels quels.
Afficher les textes (message, note de l'hôtel) **comme du texte**.
