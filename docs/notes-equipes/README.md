# Notes aux équipes : service Services du séjour

Ce que chaque équipe doit faire pour que le service marche avec le reste
d'Atoo. Le contrat complet est dans [../contrat-services-sejour.md](../contrat-services-sejour.md).

| Équipe | Note | Bloquant ? |
| --- | --- | --- |
| Identité et droits | [auth.md](auth.md) : Keycloak (déjà en place), permission `stay.requests` dans `staff.access.updated` | oui, pour l'hôtel |
| Hébergement | [hebergement.md](hebergement.md) : messages d'arrivée et de départ, nom du voyageur | oui, pour créer une demande (les messages) ; non pour le nom |
| Application client (mobile) | [client-mobile.md](client-mobile.md) : nouvelle adresse, temps réel, retrait de « Message » | oui, pour l'intégration |
| Atoo Business (web) | [business-web.md](business-web.md) : nouvelles routes, temps réel | oui, pour l'intégration |

Ordre conseillé : droits et messages d'Hébergement d'abord (le service ne fait rien sans
eux), puis les deux applications. En attendant, tout se teste avec l'infra
commune locale (README, « Outils de développement »).

Ce service n'appelle aucun autre service : il reçoit des messages
(`staff.access.updated`, `stay.checked_in`, `stay.checked_out`) et vérifie les
jetons Keycloak avec les clés publiques des realms.
