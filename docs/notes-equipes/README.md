# Notes aux équipes : service Services du séjour

Ce que chaque équipe doit faire pour que le service marche avec le reste
d'Atoo. Le contrat complet est dans [../contrat-services-sejour.md](../contrat-services-sejour.md).

| Équipe | Note | Bloquant ? |
| --- | --- | --- |
| Authentification (Spring) | [auth.md](auth.md) : permission `stay.requests` | oui, pour l'hôtel |
| Réservation (Spring) | [reservation.md](reservation.md) : statuts d'arrivée et de départ | oui, pour créer une demande |
| Application client (mobile) | [client-mobile.md](client-mobile.md) : nouvelle adresse, temps réel, retrait de « Message » | oui, pour l'intégration |
| Atoo Business (web) | [business-web.md](business-web.md) : nouvelles routes, temps réel | oui, pour l'intégration |

Ordre conseillé : Auth et Réservation d'abord (le service ne fait rien sans
eux), puis les deux applications. En attendant, tout se teste sans Spring
(README, « Tester en local sans Spring »).

Ce qui est déjà réglé avec le service Communication vaut aussi ici : même
format de jeton, `establishmentPublicId` dans le jeton employé, `sub` UUID,
même secret de développement, même endpoint de lecture d'une réservation.
