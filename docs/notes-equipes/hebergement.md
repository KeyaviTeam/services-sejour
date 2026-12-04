# Note à l'équipe Hébergement

**En bref :** le service Services du séjour ne vous appelle plus. Il lit vos
messages d'arrivée et de départ. Une seule demande : ajouter le **nom du
voyageur** à l'arrivée, en champ facultatif.

## Ce que nous lisons (bloquant pour créer une demande)

Les messages déjà au contrat (atoo-contracts), exchange `atoo.reservation`,
file `sejour.reservation-events` :

| Message | Ce qu'il fait chez nous | Champs lus |
| --- | --- | --- |
| `stay.checked_in` v1 | Le voyageur peut faire des demandes et noter son séjour | `reservationId`, `reference`, `establishmentId`, `clientSubject`, `checkedInAt`, `checkOut`, `rooms[].code` |
| `stay.checked_out` v1 | Plus de demande ; l'avis reste possible | `reservationId`, `reference`, `establishmentId`, `clientSubject`, `checkedOutAt` |

Ce que nous en attendons :

- **`clientSubject`** : le compte Keycloak du voyageur. C'est lui, et lui seul,
  qui pourra faire des demandes pour ce séjour. `null` (pas de compte) : le
  séjour n'ouvre rien dans l'appli.
- **Une réservation ne change ni d'hôtel ni de référence.** Un message qui le
  ferait est rejeté (file d'erreur), comme une référence déjà prise par une
  autre réservation.
- **Changement de chambre** : renvoyez `stay.checked_in` pour la même
  réservation, avec un `occurredAt` plus récent. Le plus récent l'emporte ; un
  renvoi plus ancien est ignoré.
- **Le départ est définitif** chez nous. S'il faut un jour « annuler un
  départ », il faudra un message à part : dites-le-nous.
- Numéros de chambre : 20 caractères au plus, 20 chambres au plus par séjour.

## À ajouter (non bloquant) : `guestName`

La réception d'Atoo Business affichait le nom du voyageur sur chaque demande.
Nous ne l'avons plus. Nous proposons un champ **facultatif** dans
`stay.checked_in` v1 :

```json
"guestName": "Awa Traoré"
```

- Facultatif : ajout compatible (règle des contrats), aucun consommateur ne
  casse. Nous le lisons déjà s'il est présent.
- Le nom tel qu'il doit s'afficher à la réception (120 caractères au plus ;
  au-delà, nous coupons).
- `null` ou absent : la réception voit la chambre et la référence.

## Plus tard (non bloquant)

- **Saisie au comptoir.** La réception voudra créer une demande pour un client
  qui appelle. Avec la copie des séjours, nous n'aurons sans doute besoin de
  rien de plus de votre côté ; nous vous le confirmerons.
