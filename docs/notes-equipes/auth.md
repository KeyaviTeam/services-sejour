# Note à l'équipe Authentification

**En bref :** une permission de plus, `stay.requests`, et rien d'autre :
le reste est déjà demandé pour le service Communication.

## À faire (bloquant pour l'hôtel)

1. **Permission `stay.requests`** dans le claim `permissions` du jeton
   employé : voir et traiter les demandes des voyageurs (commandes, ménage,
   activités, assistance) et lire les avis.
   - À donner à : réception, gérants. Pas forcément au service d'étage : à
     décider avec les hôtels (un rôle ménage qui ne voit que les demandes
     « ménage » viendra peut-être plus tard).
   - Le propriétaire (`isOwner: true`) l'a d'office, comme chez vous.
2. **Rappel, déjà demandé pour Communication** : `establishmentPublicId`
   (UUID de l'hôtel) dans le jeton employé, `sub` = UUID public du compte,
   même `JWT_SECRET` de développement partagé.

## Comment vérifier

```http
GET http://localhost:5081/api/v1/stay-services/session
Authorization: Bearer <jeton>
```

La réponse dit pour qui le service vous prend (`principalType`, `subject`,
`establishmentId`). Puis `GET /api/v1/stay-services/hotel/requests` : 200 avec
la permission, 403 sans.

## Ce que le back-office n'a pas

Aucun accès ATOO aux demandes : elles restent entre le voyageur et son hôtel.
Un agent avec n'importe quelle permission reçoit 403.
