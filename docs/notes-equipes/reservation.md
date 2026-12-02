# Note à l'équipe Réservation

**En bref :** le même endpoint que pour le service Communication, avec une
information de plus : **le voyageur est-il arrivé, ou parti ?**

## À faire (bloquant pour créer une demande)

```http
GET /api/v1/booking/reservations/{reference}
Authorization: Bearer <jeton du voyageur>
```

Même règle que pour Communication : 200 seulement si la réservation
appartient au voyageur du jeton, 404 sinon. Même réponse JSON. Ce service lit
`reference`, `establishmentPublicId`, `guestName`, `roomNumber` et `status`.

**Le statut doit dire si l'arrivée et le départ sont enregistrés.** Nous
avons supposé :

| Effet chez nous | Statut supposé |
| --- | --- |
| Le voyageur peut faire des demandes et noter son séjour | `CHECKED_IN` |
| Plus de demande, mais l'avis reste possible | `CHECKED_OUT` |
| Tout autre statut (confirmée, annulée…) : ni demande ni avis | — |

Les noms sont réglables chez nous sans toucher au code
(`ReservationService__InHouseStatuses`, `ReservationService__DepartedStatuses`).
**Question :** quels sont vos noms exacts ? Si l'arrivée est un autre champ
que le statut (par exemple `checkedInAt`), dites-le : on s'adapte.

`roomNumber` : la ou les chambres du séjour au moment de la demande, pour que
la réception sache où aller (120 caractères au plus ; plusieurs chambres
séparées par des virgules).

## Plus tard (non bloquant)

- **Saisie au comptoir.** La réception voudra créer une demande pour un
  client qui appelle. Il faudra alors un endpoint de service à service pour
  lire une réservation **sans le jeton du voyageur** et vérifier qu'elle est
  dans l'hôtel de l'employé. C'est le même besoin que « l'hôtel écrit en
  premier » côté Communication : un seul endpoint servira les deux.
