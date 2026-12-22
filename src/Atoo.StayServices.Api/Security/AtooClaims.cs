namespace Atoo.StayServices.Api.Security;

/// <summary>
/// Noms des claims lus dans les jetons Keycloak, et de celui que CE service
/// ajoute après vérification.
/// </summary>
public static class AtooClaims
{
    /// <summary>Identifiant Keycloak de la personne (UUID).</summary>
    public const string Subject = "sub";

    /// <summary>Catégorie du jeton chez Keycloak : seul <see cref="AccessTokenType"/> ouvre l'API.</summary>
    public const string TokenType = "typ";

    /// <summary>Application qui a obtenu le jeton (<c>atoo-business</c>, <c>atoo-mobile</c>…).</summary>
    public const string AuthorizedParty = "azp";

    /// <summary>Nom du compte ; pour un compte de service : <c>service-account-&lt;client&gt;</c>.</summary>
    public const string PreferredUsername = "preferred_username";

    /// <summary>Préfixe que Keycloak donne au compte d'un client en client_credentials.</summary>
    public const string ServiceAccountPrefix = "service-account-";

    /// <summary>Rôles du realm, sous la forme <c>{"roles":["hotel-staff"]}</c>.</summary>
    public const string RealmAccess = "realm_access";

    /// <summary>
    /// Ajouté par ce service : la nature de l'appelant (<see cref="CallerKinds"/>).
    /// Un claim de même nom présent dans le jeton est retiré avant : seul le
    /// service décide de ce qu'il pose.
    /// </summary>
    public const string Kind = "atoo:kind";

    /// <summary>Seule valeur de <see cref="TokenType"/> acceptée : un jeton d'accès.</summary>
    public const string AccessTokenType = "Bearer";
}

/// <summary>
/// Les natures d'appelant. Périmètres disjoints : un voyageur n'a aucun droit
/// hôtelier, un employé ne fait pas de demande au nom d'un voyageur.
/// </summary>
/// <remarks>
/// Un seul service appelle celui-ci : Communication (réceptionniste virtuel),
/// sur les routes internes, avec son compte de service. Tout autre compte de
/// service est refusé (voir <see cref="KeycloakOptions.ServiceApplications"/>).
/// </remarks>
public static class CallerKinds
{
    /// <summary>Voyageur, application mobile (realm <c>client</c>, rôle <c>client</c>).</summary>
    public const string Guest = "GUEST";

    /// <summary>Personnel d'un hôtel, Atoo Business (realm <c>business</c>, rôle <c>hotel-staff</c>).</summary>
    public const string Staff = "STAFF";

    /// <summary>Équipe ATOO, back-office (realm <c>business</c>, rôle <c>atoo-admin</c>) : carte de départ seulement.</summary>
    public const string Backoffice = "BACKOFFICE";

    /// <summary>Compte de service autorisé (Communication) : routes internes seulement.</summary>
    public const string Service = "SERVICE";
}

/// <summary>Rôles Keycloak attendus (atoo-infra, <c>keycloak/realms</c>).</summary>
public static class KeycloakRoles
{
    public const string Guest = "client";
    public const string HotelStaff = "hotel-staff";
    public const string AtooAdmin = "atoo-admin";
}

/// <summary>Noms des politiques d'autorisation, à poser sur chaque groupe de routes.</summary>
public static class AtooPolicies
{
    /// <summary>Voyageur (application mobile).</summary>
    public const string Client = "atoo-client";

    /// <summary>Employé qui voit et traite les demandes des voyageurs de l'hôtel choisi.</summary>
    public const string StayRequests = "atoo-stay-requests";

    /// <summary>
    /// Canal temps réel : un voyageur (ses demandes), ou un employé avec
    /// <c>stay.requests</c> (celles de l'hôtel choisi).
    /// </summary>
    public const string Realtime = "atoo-realtime";

    /// <summary>Employé qui lit la carte des services de l'hôtel (<c>tarifs.view</c>).</summary>
    public const string MenuRead = "atoo-menu-read";

    /// <summary>Employé qui change la carte et ses prix (<c>tarifs.update</c>).</summary>
    public const string MenuWrite = "atoo-menu-write";

    /// <summary>Équipe ATOO qui tient la carte de départ (<c>platform.settings.manage</c>).</summary>
    public const string MenuTemplate = "atoo-menu-template";

    /// <summary>Équipe ATOO qui lit les avis des voyageurs, tous hôtels (<c>platform.reservations.read</c>).</summary>
    public const string FeedbackRead = "atoo-feedback-read";

    /// <summary>Équipe ATOO qui suit la santé de la plateforme (<c>platform.settings.manage</c>).</summary>
    public const string HealthRead = "atoo-health-read";

    /// <summary>
    /// Réceptionniste virtuel (service Communication) : lire la carte d'un
    /// hôtel, créer une demande au nom du voyageur qui a appelé.
    /// </summary>
    public const string InternalReceptionist = "atoo-internal-receptionist";
}

/// <summary>
/// Permissions du personnel utilisées par ce service. Elles arrivent par le
/// message <c>staff.access.updated</c>, pas dans le jeton.
/// </summary>
public static class AtooPermissions
{
    /// <summary>Voir et traiter les demandes du séjour, lire les avis (réception, gérants).</summary>
    public const string StayRequests = "stay.requests";

    /// <summary>Voir les prix (dont la carte des services).</summary>
    public const string TarifsView = "tarifs.view";

    /// <summary>Changer les prix (dont la carte des services).</summary>
    public const string TarifsUpdate = "tarifs.update";

    /// <summary>Back-office : réglages de la plateforme, dont la carte de départ, et page « Santé d'Atoo ».</summary>
    public const string PlatformSettings = "platform.settings.manage";

    /// <summary>
    /// Back-office : suivre les réservations de la plateforme. Les avis des
    /// voyageurs vont à l'équipe qui suit les séjours.
    /// </summary>
    public const string PlatformReservationsRead = "platform.reservations.read";
}
