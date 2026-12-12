using Atoo.StayServices.Api.Domain;
using Atoo.StayServices.Api.Endpoints;
using Atoo.StayServices.Api.Persistence;
using Atoo.StayServices.Api.Stays;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Atoo.StayServices.Api.Application;

/// <summary>
/// La carte des services : celle de chaque hôtel, et la carte de départ
/// tenue par ATOO.
/// </summary>
/// <remarks>
/// <para>
/// <b>Qui voit quoi.</b> L'hôtel voit et change SA carte (identifiant de
/// l'hôtel vérifié par l'autorisation). Le voyageur ne lit que les services
/// visibles de l'hôtel où il est installé. ATOO ne lit ni ne change la carte
/// d'un hôtel : seulement la carte de départ.
/// </para>
/// <para>
/// <b>La carte de départ est copiée une seule fois</b>, la première fois que
/// l'hôtel ouvre sa carte : il part d'une liste prête, puis elle est à lui.
/// </para>
/// </remarks>
public sealed class MenuService(StayServicesDbContext db, StayDirectory stays, TimeProvider clock)
{
    // =================================================================
    // HÔTEL
    // =================================================================

    public async Task<IReadOnlyList<HotelMenuItemView>> HotelMenuAsync(Guid hotelId, CancellationToken ct)
    {
        await InitializeAsync(hotelId, ct);
        var items = await db.MenuItems.AsNoTracking()
            .Where(i => i.EstablishmentId == hotelId)
            .OrderBy(i => i.Position).ThenBy(i => i.CreatedAt)
            .ToListAsync(ct);
        return [.. items.Select(HotelMenuItemView.Of)];
    }

    public async Task<HotelMenuItemView> CreateAsync(Guid hotelId, MenuItemBody body, CancellationToken ct)
    {
        await InitializeAsync(hotelId, ct);
        var spec = Read(body);
        var count = await db.MenuItems.CountAsync(i => i.EstablishmentId == hotelId, ct);
        if (count >= MenuRules.MaxItemsPerMenu)
        {
            throw new RuleException(RuleCode.MenuFull, $"Une carte compte {MenuRules.MaxItemsPerMenu} services au plus.");
        }
        var last = await db.MenuItems.Where(i => i.EstablishmentId == hotelId).MaxAsync(i => (int?)i.Position, ct) ?? 0;
        var item = MenuItem.Create(hotelId, spec, body.Offered ?? true, last + 1, clock.GetUtcNow());
        db.MenuItems.Add(item);
        await db.SaveChangesAsync(ct);
        return HotelMenuItemView.Of(item);
    }

    public Task<HotelMenuItemView> UpdateAsync(Guid hotelId, Guid itemId, MenuItemBody body, CancellationToken ct) =>
        ConflictRetry.RunAsync(db, async () =>
        {
            var spec = Read(body);
            var item = await db.MenuItems.SingleOrDefaultAsync(i => i.Id == itemId && i.EstablishmentId == hotelId, ct)
                ?? throw ItemNotFound();
            item.Update(spec, body.Offered ?? item.Offered, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return HotelMenuItemView.Of(item);
        });

    /// <summary>Retire un service. Les demandes passées gardent leurs lignes (nom et prix figés).</summary>
    public async Task DeleteAsync(Guid hotelId, Guid itemId, CancellationToken ct)
    {
        var deleted = await db.MenuItems.Where(i => i.Id == itemId && i.EstablishmentId == hotelId).ExecuteDeleteAsync(ct);
        if (deleted == 0)
        {
            throw ItemNotFound();
        }
    }

    /// <summary>Range la carte dans l'ordre donné (tous les services de l'hôtel, chacun une fois).</summary>
    public async Task<IReadOnlyList<HotelMenuItemView>> ReorderAsync(Guid hotelId, ReorderBody body, CancellationToken ct)
    {
        var items = await db.MenuItems.Where(i => i.EstablishmentId == hotelId).ToListAsync(ct);
        ApplyOrder(items, body, i => i.Id, (i, p) => i.MoveTo(p));
        await db.SaveChangesAsync(ct);
        return [.. items.OrderBy(i => i.Position).Select(HotelMenuItemView.Of)];
    }

    /// <summary>
    /// Copie la carte de départ chez l'hôtel, une seule fois. Deux premières
    /// ouvertures simultanées : la clé de <c>menu_initialization</c> n'en
    /// laisse passer qu'une, l'autre ne copie rien.
    /// </summary>
    private async Task InitializeAsync(Guid hotelId, CancellationToken ct)
    {
        if (await db.MenuInitializations.AnyAsync(i => i.EstablishmentId == hotelId, ct))
        {
            return;
        }

        var now = clock.GetUtcNow();
        var template = await db.MenuTemplate.AsNoTracking().OrderBy(t => t.Position).ToListAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.MenuInitializations.Add(MenuInitialization.For(hotelId, now));
        db.MenuItems.AddRange(template.Select(t => MenuItem.CopyOf(hotelId, t, now)));
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Une autre requête vient de faire la copie : rien à refaire.
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    // =================================================================
    // VOYAGEUR
    // =================================================================

    /// <summary>
    /// La carte de l'hôtel où le voyageur est installé : services visibles
    /// seulement, rangés par rubrique. Séjour inconnu, à quelqu'un d'autre ou
    /// pas commencé : la même réponse « pas encore arrivé ».
    /// </summary>
    public async Task<IReadOnlyList<GuestMenuSectionView>> GuestMenuAsync(Guid guestId, string reference, CancellationToken ct)
    {
        var stay = await stays.FindForGuestAsync(reference, guestId, ct);
        if (stay is null || stay.Presence != StayPresence.InHouse)
        {
            throw ServiceRequest.NotInHouse();
        }

        var now = clock.GetUtcNow();
        var items = await db.MenuItems.AsNoTracking()
            .Where(i => i.EstablishmentId == stay.EstablishmentId && i.Offered)
            .OrderBy(i => i.Position).ThenBy(i => i.CreatedAt)
            .ToListAsync(ct);
        return [.. items.Where(i => i.IsVisible)
            .GroupBy(i => i.Section, StringComparer.Ordinal)
            .Select(g => new GuestMenuSectionView(g.Key, g.First().Category, [.. g.Select(i => GuestMenuItemView.Of(i, now))]))];
    }

    // =================================================================
    // RÉCEPTIONNISTE VIRTUEL (service Communication)
    // =================================================================

    /// <summary>
    /// Ce que le voyageur verrait sur la carte de l'hôtel : services offerts
    /// et visibles seulement, sans rien de l'organisation interne (équipe,
    /// prix suggéré). Lu par le réceptionniste virtuel pour répondre au téléphone.
    /// </summary>
    /// <remarks>Ne crée pas la carte d'un hôtel qui ne l'a jamais ouverte : rien n'est écrit ici.</remarks>
    public async Task<IReadOnlyList<InternalMenuLineView>> MenuForReceptionistAsync(Guid hotelId, CancellationToken ct)
    {
        var items = await db.MenuItems.AsNoTracking()
            .Where(i => i.EstablishmentId == hotelId && i.Offered)
            .OrderBy(i => i.Position).ThenBy(i => i.CreatedAt)
            .ToListAsync(ct);
        return [.. items.Where(i => i.IsVisible).Select(InternalMenuLineView.Of)];
    }

    // =================================================================
    // ATOO : CARTE DE DÉPART
    // =================================================================

    public async Task<IReadOnlyList<TemplateItemView>> TemplateAsync(CancellationToken ct)
    {
        var items = await db.MenuTemplate.AsNoTracking().OrderBy(t => t.Position).ToListAsync(ct);
        return [.. items.Select(TemplateItemView.Of)];
    }

    public async Task<TemplateItemView> CreateTemplateItemAsync(MenuItemBody body, CancellationToken ct)
    {
        var spec = Read(body);
        if (await db.MenuTemplate.CountAsync(ct) >= MenuRules.MaxItemsPerMenu)
        {
            throw new RuleException(RuleCode.MenuFull, $"La carte de départ compte {MenuRules.MaxItemsPerMenu} services au plus.");
        }
        var last = await db.MenuTemplate.MaxAsync(t => (int?)t.Position, ct) ?? 0;
        var item = MenuTemplateItem.Create(spec, body.Offered ?? true, last + 1, clock.GetUtcNow());
        db.MenuTemplate.Add(item);
        await db.SaveChangesAsync(ct);
        return TemplateItemView.Of(item);
    }

    public Task<TemplateItemView> UpdateTemplateItemAsync(Guid itemId, MenuItemBody body, CancellationToken ct) =>
        ConflictRetry.RunAsync(db, async () =>
        {
            var spec = Read(body);
            var item = await db.MenuTemplate.SingleOrDefaultAsync(t => t.Id == itemId, ct) ?? throw ItemNotFound();
            item.Update(spec, body.Offered ?? item.DefaultOffered, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return TemplateItemView.Of(item);
        });

    /// <summary>Retire un service de la carte de départ ; les cartes déjà copiées le gardent.</summary>
    public async Task DeleteTemplateItemAsync(Guid itemId, CancellationToken ct)
    {
        if (await db.MenuTemplate.Where(t => t.Id == itemId).ExecuteDeleteAsync(ct) == 0)
        {
            throw ItemNotFound();
        }
    }

    public async Task<IReadOnlyList<TemplateItemView>> ReorderTemplateAsync(ReorderBody body, CancellationToken ct)
    {
        var items = await db.MenuTemplate.ToListAsync(ct);
        ApplyOrder(items, body, t => t.Id, (t, p) => t.MoveTo(p));
        await db.SaveChangesAsync(ct);
        return [.. items.OrderBy(t => t.Position).Select(TemplateItemView.Of)];
    }

    // =================================================================

    private static MenuItemSpec Read(MenuItemBody? body)
    {
        if (body is null)
        {
            throw new RuleException(RuleCode.InvalidMenuItem, "Service requis.");
        }
        return MenuItemSpec.Read(body.Section, body.Category, body.Name, body.Description, body.PriceKind, body.Price,
            body.DelayMinutes, body.OnBooking, body.AvailableFrom, body.AvailableTo, body.MaxQuantity, body.Team);
    }

    /// <summary>L'ordre doit citer chaque service une fois, ni plus ni moins : sinon on refuse, rien n'est déplacé.</summary>
    private static void ApplyOrder<T>(List<T> items, ReorderBody? body, Func<T, Guid> id, Action<T, int> move)
    {
        var ids = body?.Ids ?? [];
        if (ids.Count != items.Count || ids.Distinct().Count() != ids.Count || !items.Select(id).ToHashSet().SetEquals(ids))
        {
            throw new RuleException(RuleCode.InvalidMenuItem, "L'ordre doit citer chaque service de la carte une fois.");
        }
        var byId = items.ToDictionary(id);
        for (var i = 0; i < ids.Count; i++)
        {
            move(byId[ids[i]], i + 1);
        }
    }

    private static RuleException ItemNotFound() => new(RuleCode.MenuItemNotFound, "Service introuvable.");
}
