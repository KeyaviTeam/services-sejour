namespace Atoo.StayServices.Api.Domain;

/// <summary>
/// Les droits d'un membre de l'équipe ATOO dans le back-office, recopiés depuis
/// le message <c>backoffice.access.updated</c> (publié par identity-service).
/// </summary>
/// <remarks>
/// Même principe que <see cref="StaffAccess"/> : le jeton dit QUI est la
/// personne (rôle <c>atoo-admin</c>), cette copie dit ce qu'elle peut faire.
/// Fermé par défaut : sans ligne, ou ligne retirée, rien n'est permis. Un
/// retrait garde la ligne et sa révision, pour qu'un vieux message ne rende
/// pas des droits retirés.
/// </remarks>
public sealed class BackofficeAccess
{
    private BackofficeAccess()
    {
    }

    public Guid Subject { get; private set; }
    public string Role { get; private set; } = string.Empty;
    public string[] Permissions { get; private set; } = [];
    public bool Revoked { get; private set; }
    public long Revision { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool Allows(string permission) => !Revoked && Permissions.Contains(permission, StringComparer.Ordinal);
}
