using System.Globalization;

namespace Atoo.StayServices.Api.Domain;

/// <summary>Comment un service de la carte se paie.</summary>
public enum PriceKind
{
    /// <summary>Prix fixé par l'hôtel. Sans prix, le service reste caché.</summary>
    Fixed,

    /// <summary>Offert : rien ne s'ajoute à la facture.</summary>
    Free,

    /// <summary>
    /// Sur demande : l'hôtel annonce le prix en acceptant, et le voyageur le
    /// confirme avant que la demande avance.
    /// </summary>
    OnRequest,
}

/// <summary>Limites de la carte, en un seul endroit (le contrat les reprend).</summary>
public static class MenuRules
{
    public const int SectionMaxLength = 40;
    public const int NameMaxLength = 60;
    public const int DescriptionMaxLength = 120;
    public const int TeamMaxLength = 60;
    public const int GuestNoteMaxLength = 200;

    /// <summary>Quantité d'un même service dans une demande, au plus.</summary>
    public const int MaxQuantityCeiling = 20;
    public const int DefaultMaxQuantity = 10;

    /// <summary>Services d'une carte, au plus : une carte d'hôtel tient largement dedans.</summary>
    public const int MaxItemsPerMenu = 200;

    /// <summary>Lignes d'une commande, au plus.</summary>
    public const int MaxLinesPerOrder = 20;

    /// <summary>Une demande « sur réservation » se fait au plus 30 jours à l'avance.</summary>
    public static readonly TimeSpan MaxBookingAhead = TimeSpan.FromDays(30);

    /// <summary>
    /// Heure de l'hôtel. La Côte d'Ivoire vit à l'heure GMT toute l'année,
    /// sans heure d'été : l'heure de l'hôtel est l'heure UTC. À revoir le
    /// jour où un hôtel ouvre ailleurs (fuseau par hôtel).
    /// </summary>
    public static TimeOnly HotelTime(DateTimeOffset instant) => TimeOnly.FromDateTime(instant.UtcDateTime);

    public static string Required(string? value, int maxLength, RuleCode code, string what)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            throw new RuleException(code, $"{what} est obligatoire.");
        }
        if (text.Length > maxLength)
        {
            throw new RuleException(code, $"{what} ne doit pas dépasser {maxLength} caractères.");
        }
        return text;
    }

    public static string? Limited(string? value, int maxLength, RuleCode code, string what)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var text = value.Trim();
        return text.Length <= maxLength ? text
            : throw new RuleException(code, $"{what} ne doit pas dépasser {maxLength} caractères.");
    }

    public static PriceKind ParsePriceKind(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "FIXED" or null or "" => PriceKind.Fixed,
        "FREE" => PriceKind.Free,
        "ON_REQUEST" => PriceKind.OnRequest,
        _ => throw new RuleException(RuleCode.InvalidMenuItem, "Type de prix inconnu : FIXED, FREE ou ON_REQUEST."),
    };

    /// <summary>Lit « 06:30 ». Vide : <c>null</c>.</summary>
    public static TimeOnly? ParseTime(string? value, string what)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        return TimeOnly.TryParseExact(value.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : throw new RuleException(RuleCode.InvalidMenuItem, $"{what} : heure au format HH:mm, par exemple 06:30.");
    }

    public static string? FormatTime(TimeOnly? time) => time?.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Montant en FCFA : entier, de 1 au plafond des demandes.</summary>
    public static decimal? Price(decimal? value, string what)
    {
        if (value is null)
        {
            return null;
        }
        if (value <= 0 || value > RequestRules.MaxAmount || value != decimal.Truncate(value.Value))
        {
            throw new RuleException(RuleCode.InvalidAmount,
                $"{what} : un nombre entier de francs CFA, supérieur à 0, sans zéro de trop.");
        }
        return value;
    }
}

/// <summary>
/// Ce qu'un service de la carte propose, saisi par l'hôtel (ou par ATOO pour
/// la carte de départ). Vérifié ici une fois pour toutes : les deux cartes
/// suivent les mêmes règles.
/// </summary>
public sealed record MenuItemSpec(
    string Section,
    ServiceCategory Category,
    string Name,
    string? Description,
    PriceKind PriceKind,
    decimal? Price,
    int? DelayMinutes,
    bool OnBooking,
    TimeOnly? AvailableFrom,
    TimeOnly? AvailableTo,
    int MaxQuantity,
    string? Team)
{
    public static MenuItemSpec Read(
        string? section, string? category, string? name, string? description, string? priceKind, decimal? price,
        int? delayMinutes, bool? onBooking, string? availableFrom, string? availableTo, int? maxQuantity, string? team)
    {
        var kind = MenuRules.ParsePriceKind(priceKind);
        var from = MenuRules.ParseTime(availableFrom, "Début des horaires");
        var to = MenuRules.ParseTime(availableTo, "Fin des horaires");
        if ((from is null) != (to is null) || (from is not null && from == to))
        {
            throw new RuleException(RuleCode.InvalidMenuItem,
                "Horaires : un début et une fin différents, ou aucun des deux (toute la journée).");
        }
        if (delayMinutes is < 0 or > RequestRules.MaxDelayMinutes)
        {
            throw new RuleException(RuleCode.InvalidDelay, "Le délai doit tenir dans la journée.");
        }
        var max = maxQuantity ?? MenuRules.DefaultMaxQuantity;
        if (max is < 1 or > MenuRules.MaxQuantityCeiling)
        {
            throw new RuleException(RuleCode.InvalidMenuItem,
                $"Quantité maximale : de 1 à {MenuRules.MaxQuantityCeiling}.");
        }

        return new MenuItemSpec(
            MenuRules.Required(section, MenuRules.SectionMaxLength, RuleCode.InvalidMenuItem, "La rubrique"),
            RequestRules.ParseCategory(category),
            MenuRules.Required(name, MenuRules.NameMaxLength, RuleCode.InvalidMenuItem, "Le nom"),
            MenuRules.Limited(description, MenuRules.DescriptionMaxLength, RuleCode.InvalidMenuItem, "La précision"),
            kind,
            // Un prix n'a de sens que pour un service à prix fixe : ailleurs il est ignoré.
            kind == PriceKind.Fixed ? MenuRules.Price(price, "Le prix") : null,
            onBooking == true ? null : delayMinutes,
            onBooking == true,
            from,
            to,
            max,
            MenuRules.Limited(team, MenuRules.TeamMaxLength, RuleCode.InvalidMenuItem, "L'équipe"));
    }
}

/// <summary>
/// Un service de la carte d'un hôtel : ce que le voyageur peut commander
/// depuis sa chambre, avec son prix.
/// </summary>
/// <remarks>
/// <para>
/// <b>Visible seulement s'il est proposé ET payable.</b> Un service à prix
/// fixe sans prix (copié de la carte de départ, pas encore confirmé par
/// l'hôtel) reste caché : le voyageur ne voit jamais un prix que l'hôtel n'a
/// pas choisi.
/// </para>
/// <para>
/// Changer un prix ne touche pas les demandes passées : chacune garde le prix
/// au moment de la commande (<see cref="ServiceRequestLine"/>).
/// </para>
/// </remarks>
public sealed class MenuItem
{
    private MenuItem()
    {
    }

    public Guid Id { get; private set; }
    public Guid EstablishmentId { get; private set; }

    /// <summary>Service de la carte de départ dont il vient, ou <c>null</c> s'il a été créé par l'hôtel.</summary>
    public Guid? TemplateItemId { get; private set; }

    public string Section { get; private set; } = string.Empty;
    public ServiceCategory Category { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public PriceKind PriceKind { get; private set; }

    /// <summary>Prix choisi par l'hôtel (FCFA), pour un service à prix fixe.</summary>
    public decimal? Price { get; private set; }

    /// <summary>Prix conseillé par ATOO, montré à l'hôtel tant qu'il n'a pas mis le sien.</summary>
    public decimal? SuggestedPrice { get; private set; }

    public int? DelayMinutes { get; private set; }

    /// <summary>Vrai : le voyageur choisit le jour et l'heure (navette, massage…).</summary>
    public bool OnBooking { get; private set; }

    public TimeOnly? AvailableFrom { get; private set; }
    public TimeOnly? AvailableTo { get; private set; }
    public int MaxQuantity { get; private set; }

    /// <summary>Équipe qui s'en charge d'habitude, proposée quand la réception accepte.</summary>
    public string? Team { get; private set; }

    public bool Offered { get; private set; }
    public int Position { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public uint Version { get; private set; }

    public bool IsVisible => Offered && (PriceKind != PriceKind.Fixed || Price is not null);

    /// <summary>Commandable à cette heure ? Une plage peut passer minuit (22:00–02:00).</summary>
    public bool IsAvailableAt(DateTimeOffset instant)
    {
        if (AvailableFrom is not { } from || AvailableTo is not { } to)
        {
            return true;
        }
        var time = MenuRules.HotelTime(instant);
        return from < to ? time >= from && time < to : time >= from || time < to;
    }

    public static MenuItem Create(Guid hotelId, MenuItemSpec spec, bool offered, int position, DateTimeOffset now) =>
        new MenuItem
        {
            Id = Guid.CreateVersion7(now),
            EstablishmentId = hotelId,
            CreatedAt = now,
            Position = position,
        }.Apply(spec, offered, now);

    /// <summary>Copie d'un service de la carte de départ : le prix conseillé est gardé à part, pas proposé.</summary>
    public static MenuItem CopyOf(Guid hotelId, MenuTemplateItem template, DateTimeOffset now)
    {
        var item = new MenuItem
        {
            Id = Guid.CreateVersion7(now),
            EstablishmentId = hotelId,
            TemplateItemId = template.Id,
            SuggestedPrice = template.SuggestedPrice,
            CreatedAt = now,
            Position = template.Position,
        };
        // Prix laissé vide : le service reste caché tant que l'hôtel n'a pas
        // choisi le sien (sauf s'il est offert ou sur demande).
        item.Apply(template.Spec() with { Price = null }, template.DefaultOffered, now);
        return item;
    }

    public void Update(MenuItemSpec spec, bool offered, DateTimeOffset now) => Apply(spec, offered, now);

    public void MoveTo(int position) => Position = position;

    private MenuItem Apply(MenuItemSpec spec, bool offered, DateTimeOffset now)
    {
        Section = spec.Section;
        Category = spec.Category;
        Name = spec.Name;
        Description = spec.Description;
        PriceKind = spec.PriceKind;
        Price = spec.Price;
        DelayMinutes = spec.DelayMinutes;
        OnBooking = spec.OnBooking;
        AvailableFrom = spec.AvailableFrom;
        AvailableTo = spec.AvailableTo;
        MaxQuantity = spec.MaxQuantity;
        Team = spec.Team;
        Offered = offered;
        UpdatedAt = now;
        return this;
    }
}

/// <summary>
/// Un service de la carte de départ, tenue par ATOO dans le back-office.
/// Elle est copiée dans la carte d'un hôtel la première fois qu'il l'ouvre ;
/// la changer ensuite ne touche pas les cartes déjà copiées.
/// </summary>
public sealed class MenuTemplateItem
{
    private MenuTemplateItem()
    {
    }

    public Guid Id { get; private set; }
    public string Section { get; private set; } = string.Empty;
    public ServiceCategory Category { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public PriceKind PriceKind { get; private set; }

    /// <summary>Prix conseillé : prérempli chez l'hôtel, jamais montré au voyageur tel quel.</summary>
    public decimal? SuggestedPrice { get; private set; }

    public int? DelayMinutes { get; private set; }
    public bool OnBooking { get; private set; }
    public TimeOnly? AvailableFrom { get; private set; }
    public TimeOnly? AvailableTo { get; private set; }
    public int MaxQuantity { get; private set; }
    public string? Team { get; private set; }

    /// <summary>Proposé d'office chez l'hôtel (dès qu'il a mis son prix).</summary>
    public bool DefaultOffered { get; private set; }

    public int Position { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public uint Version { get; private set; }

    public MenuItemSpec Spec() => new(
        Section, Category, Name, Description, PriceKind, SuggestedPrice, DelayMinutes, OnBooking,
        AvailableFrom, AvailableTo, MaxQuantity, Team);

    public static MenuTemplateItem Create(MenuItemSpec spec, bool defaultOffered, int position, DateTimeOffset now) =>
        new MenuTemplateItem { Id = Guid.CreateVersion7(now), Position = position }.Apply(spec, defaultOffered, now);

    public void Update(MenuItemSpec spec, bool defaultOffered, DateTimeOffset now) => Apply(spec, defaultOffered, now);

    public void MoveTo(int position) => Position = position;

    private MenuTemplateItem Apply(MenuItemSpec spec, bool defaultOffered, DateTimeOffset now)
    {
        Section = spec.Section;
        Category = spec.Category;
        Name = spec.Name;
        Description = spec.Description;
        PriceKind = spec.PriceKind;
        SuggestedPrice = spec.Price;
        DelayMinutes = spec.DelayMinutes;
        OnBooking = spec.OnBooking;
        AvailableFrom = spec.AvailableFrom;
        AvailableTo = spec.AvailableTo;
        MaxQuantity = spec.MaxQuantity;
        Team = spec.Team;
        DefaultOffered = defaultOffered;
        UpdatedAt = now;
        return this;
    }
}

/// <summary>
/// Trace qu'une carte d'hôtel a été créée à partir de la carte de départ :
/// elle ne l'est qu'une fois, même si l'hôtel supprime ensuite tous ses services.
/// </summary>
public sealed class MenuInitialization
{
    private MenuInitialization()
    {
    }

    public Guid EstablishmentId { get; private set; }
    public DateTimeOffset InitializedAt { get; private set; }

    public static MenuInitialization For(Guid hotelId, DateTimeOffset now) => new() { EstablishmentId = hotelId, InitializedAt = now };
}

/// <summary>Un service commandé : son nom et son prix figés au moment de la commande.</summary>
public sealed class ServiceRequestLine
{
    private ServiceRequestLine()
    {
    }

    public Guid Id { get; private set; }
    public Guid ServiceRequestId { get; private set; }
    public Guid MenuItemId { get; private set; }
    public string Name { get; private set; } = string.Empty;

    /// <summary>Prix unitaire au moment de la commande ; 0 si offert ; <c>null</c> si sur demande.</summary>
    public decimal? UnitPrice { get; private set; }

    public int Quantity { get; private set; }
    public int Position { get; private set; }

    public decimal? Total => UnitPrice * Quantity;

    public static ServiceRequestLine Of(MenuItem item, int quantity, int position, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        MenuItemId = item.Id,
        Name = item.Name,
        UnitPrice = item.PriceKind switch
        {
            PriceKind.Fixed => item.Price,
            PriceKind.Free => 0m,
            _ => null,
        },
        Quantity = quantity,
        Position = position,
    };
}
