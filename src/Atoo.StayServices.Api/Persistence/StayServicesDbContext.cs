using Atoo.StayServices.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Atoo.StayServices.Api.Persistence;

/// <summary>
/// Base de données du service Services du séjour. Elle n'appartient qu'à ce
/// service : aucun autre ne la lit ni ne l'écrit, et elle n'a aucune clé
/// étrangère vers une autre base. Hôtels, voyageurs, employés et
/// réservations y sont désignés par leurs identifiants publics. Les droits
/// du personnel et les séjours y sont des COPIES, tenues à jour par message.
/// </summary>
public sealed class StayServicesDbContext(DbContextOptions<StayServicesDbContext> options) : DbContext(options)
{
    public DbSet<ServiceRequest> ServiceRequests => Set<ServiceRequest>();
    public DbSet<StayFeedback> StayFeedbacks => Set<StayFeedback>();
    public DbSet<StaffAccess> StaffAccess => Set<StaffAccess>();
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();
    public DbSet<Stay> Stays => Set<Stay>();
    public DbSet<MenuItem> MenuItems => Set<MenuItem>();
    public DbSet<MenuTemplateItem> MenuTemplate => Set<MenuTemplateItem>();
    public DbSet<MenuInitialization> MenuInitializations => Set<MenuInitialization>();
    public DbSet<BackofficeAccess> BackofficeAccess => Set<BackofficeAccess>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Une classe de configuration par table, dans ce fichier.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(StayServicesDbContext).Assembly);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // États et rubriques en toutes lettres (« Pending », « RoomService »)
        // et non en nombres : la base reste lisible par un humain ou par la
        // future facturation, et réordonner une énumération ne corrompt rien.
        configurationBuilder.Properties<ServiceStatus>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<ServiceCategory>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<PriceKind>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<RequestOrigin>().HaveConversion<string>().HaveMaxLength(10);
        configurationBuilder.Properties<BillingStatus>().HaveConversion<string>().HaveMaxLength(20);
    }
}

internal sealed class ServiceRequestConfiguration : IEntityTypeConfiguration<ServiceRequest>
{
    public void Configure(EntityTypeBuilder<ServiceRequest> request)
    {
        // Le montant n'est jamais négatif, quel que soit le chemin d'écriture.
        request.ToTable("service_request", t => t.HasCheckConstraint("ck_service_request_amount", "amount IS NULL OR amount >= 0"));
        request.HasKey(r => r.Id);
        request.Property(r => r.ReservationReference).HasMaxLength(64);
        request.Property(r => r.GuestName).HasMaxLength(200);
        request.Property(r => r.RoomNumber).HasMaxLength(Stay.RoomsMaxLength);
        request.Property(r => r.Message).HasMaxLength(RequestRules.MessageMaxLength);
        request.Property(r => r.HotelNote).HasMaxLength(RequestRules.NoteMaxLength);
        request.Property(r => r.Assignee).HasMaxLength(RequestRules.AssigneeMaxLength);
        // Montant en francs CFA : entier, mais en décimal pour ne jamais
        // passer par un nombre à virgule flottante (arrondis) d'ici à la facturation.
        request.Property(r => r.Amount).HasPrecision(12, 0);
        request.Ignore(r => r.IsOpen);
        request.Ignore(r => r.IsPricedByMenu);
        request.Property(r => r.Origin).HasDefaultValue(RequestOrigin.Free).HasSentinel(RequestOrigin.Free);
        request.Property(r => r.BillingStatus).HasDefaultValue(BillingStatus.None).HasSentinel(BillingStatus.None);
        request.Property(r => r.GuestNote).HasMaxLength(MenuRules.GuestNoteMaxLength);
        request.Property(r => r.BillingError).HasMaxLength(300);

        // Les lignes d'une commande vivent et meurent avec elle.
        request.HasMany(r => r.Lines).WithOne().HasForeignKey(l => l.ServiceRequestId).OnDelete(DeleteBehavior.Cascade);
        request.Navigation(r => r.Lines).AutoInclude();

        // Montants livrés à envoyer à la facturation, les plus anciens d'abord.
        request.HasIndex(r => r.BillingNextAttemptAt).HasFilter("billing_status = 'Pending'");

        // Colonne système « xmin » de PostgreSQL : elle change à chaque
        // écriture. Une action sur une version périmée est refusée, puis
        // rejouée sur l'état à jour (voir ConflictRetry).
        request.Property(r => r.Version).IsRowVersion();

        // Demandes d'un voyageur pour un séjour, et comptage de ses demandes en attente.
        request.HasIndex(r => new { r.ReservationReference, r.Status });

        // Liste de la réception : ouvertes (ClosedAt nul) et fermées récemment.
        request.HasIndex(r => new { r.EstablishmentId, r.ClosedAt });
    }
}

internal sealed class ServiceRequestLineConfiguration : IEntityTypeConfiguration<ServiceRequestLine>
{
    public void Configure(EntityTypeBuilder<ServiceRequestLine> line)
    {
        line.ToTable("service_request_line", t =>
        {
            t.HasCheckConstraint("ck_service_request_line_quantity", $"quantity BETWEEN 1 AND {MenuRules.MaxQuantityCeiling}");
            t.HasCheckConstraint("ck_service_request_line_price", "unit_price IS NULL OR unit_price >= 0");
        });
        line.HasKey(l => l.Id);
        line.Property(l => l.Name).HasMaxLength(MenuRules.NameMaxLength);
        line.Property(l => l.UnitPrice).HasPrecision(12, 0);
        line.Ignore(l => l.Total);
        line.HasIndex(l => l.ServiceRequestId);
    }
}

internal sealed class MenuItemConfiguration : IEntityTypeConfiguration<MenuItem>
{
    public void Configure(EntityTypeBuilder<MenuItem> item)
    {
        item.ToTable("menu_item", t =>
        {
            t.HasCheckConstraint("ck_menu_item_price", "price IS NULL OR price > 0");
            t.HasCheckConstraint("ck_menu_item_max_quantity", $"max_quantity BETWEEN 1 AND {MenuRules.MaxQuantityCeiling}");
        });
        item.HasKey(i => i.Id);
        item.Property(i => i.Section).HasMaxLength(MenuRules.SectionMaxLength);
        item.Property(i => i.Name).HasMaxLength(MenuRules.NameMaxLength);
        item.Property(i => i.Description).HasMaxLength(MenuRules.DescriptionMaxLength);
        item.Property(i => i.Team).HasMaxLength(MenuRules.TeamMaxLength);
        item.Property(i => i.Price).HasPrecision(12, 0);
        item.Property(i => i.SuggestedPrice).HasPrecision(12, 0);
        item.Property(i => i.Version).IsRowVersion();
        item.Ignore(i => i.IsVisible);
        item.HasIndex(i => new { i.EstablishmentId, i.Position });
    }
}

internal sealed class MenuTemplateItemConfiguration : IEntityTypeConfiguration<MenuTemplateItem>
{
    public void Configure(EntityTypeBuilder<MenuTemplateItem> item)
    {
        item.ToTable("menu_template_item", t =>
        {
            t.HasCheckConstraint("ck_menu_template_item_price", "suggested_price IS NULL OR suggested_price > 0");
            t.HasCheckConstraint("ck_menu_template_item_max_quantity", $"max_quantity BETWEEN 1 AND {MenuRules.MaxQuantityCeiling}");
        });
        item.HasKey(i => i.Id);
        item.Property(i => i.Section).HasMaxLength(MenuRules.SectionMaxLength);
        item.Property(i => i.Name).HasMaxLength(MenuRules.NameMaxLength);
        item.Property(i => i.Description).HasMaxLength(MenuRules.DescriptionMaxLength);
        item.Property(i => i.Team).HasMaxLength(MenuRules.TeamMaxLength);
        item.Property(i => i.SuggestedPrice).HasPrecision(12, 0);
        item.Property(i => i.Version).IsRowVersion();
        item.HasIndex(i => i.Position);
    }
}

internal sealed class MenuInitializationConfiguration : IEntityTypeConfiguration<MenuInitialization>
{
    public void Configure(EntityTypeBuilder<MenuInitialization> init)
    {
        // Clé = hôtel : deux premières ouvertures simultanées ne copient pas deux fois.
        init.ToTable("menu_initialization");
        init.HasKey(i => i.EstablishmentId);
    }
}

internal sealed class BackofficeAccessConfiguration : IEntityTypeConfiguration<BackofficeAccess>
{
    public void Configure(EntityTypeBuilder<BackofficeAccess> access)
    {
        access.ToTable("backoffice_access", t => t.HasCheckConstraint("ck_backoffice_access_revision", "revision >= 0"));
        access.HasKey(a => a.Subject);
        access.Property(a => a.Role).HasMaxLength(30);
        access.Property(a => a.Permissions).HasColumnType("text[]");
    }
}

internal sealed class StayFeedbackConfiguration : IEntityTypeConfiguration<StayFeedback>
{
    public void Configure(EntityTypeBuilder<StayFeedback> feedback)
    {
        // La note ne sort jamais de 1 à 5, quel que soit le chemin d'écriture.
        feedback.ToTable("stay_feedback", t => t.HasCheckConstraint("ck_stay_feedback_rating",
            $"rating BETWEEN {StayFeedback.MinRating} AND {StayFeedback.MaxRating}"));
        feedback.HasKey(f => f.Id);
        feedback.Property(f => f.ReservationReference).HasMaxLength(64);
        feedback.Property(f => f.Comment).HasMaxLength(StayFeedback.CommentMaxLength);
        // Tableau text[] de PostgreSQL ; vide pour les avis d'avant.
        feedback.Property(f => f.Tags).HasDefaultValueSql("'{}'::text[]");
        feedback.Property(f => f.Version).IsRowVersion();

        // Un seul avis par séjour, même si le voyageur l'envoie depuis deux
        // téléphones au même instant : la base le GARANTIT.
        feedback.HasIndex(f => f.ReservationReference).IsUnique();
    }
}

internal sealed class StaffAccessConfiguration : IEntityTypeConfiguration<StaffAccess>
{
    public void Configure(EntityTypeBuilder<StaffAccess> access)
    {
        access.ToTable("staff_access", t => t.HasCheckConstraint("ck_staff_access_revision", "revision >= 0"));

        // Une seule ligne par (hôtel, personne) : la mise à jour se fait en
        // une instruction atomique (voir StaffAccessService).
        access.HasKey(a => new { a.EstablishmentId, a.Subject });
        access.Property(a => a.Permissions).HasColumnType("text[]");
    }
}

internal sealed class StayConfiguration : IEntityTypeConfiguration<Stay>
{
    public void Configure(EntityTypeBuilder<Stay> stay)
    {
        stay.ToTable("stays");
        stay.HasKey(s => s.ReservationId);
        stay.Property(s => s.Reference).HasMaxLength(64);
        stay.Property(s => s.GuestName).HasMaxLength(Stay.GuestNameMaxLength);
        stay.Property(s => s.Rooms).HasMaxLength(Stay.RoomsMaxLength);
        stay.Property(s => s.Version).IsRowVersion();
        stay.Ignore(s => s.Presence);

        // L'appli désigne un séjour par sa référence : une seule ligne par
        // référence, et la recherche d'un voyageur (référence + compte) est directe.
        stay.HasIndex(s => s.Reference).IsUnique();
    }
}

/// <summary>
/// Les messages déjà traités (règle commune « ignorer les doublons »),
/// notés dans la même transaction que leur traitement.
/// </summary>
public sealed class ProcessedMessage
{
    public Guid MessageId { get; private set; }

    /// <summary>Ce qui a traité le message : ici, son type.</summary>
    public string Handler { get; private set; } = string.Empty;

    public DateTimeOffset ProcessedAt { get; private set; }
}

internal sealed class ProcessedMessageConfiguration : IEntityTypeConfiguration<ProcessedMessage>
{
    public void Configure(EntityTypeBuilder<ProcessedMessage> message)
    {
        // Même table que celle du guide RabbitMQ d'atoo-infra.
        message.ToTable("processed_messages");
        message.HasKey(m => new { m.MessageId, m.Handler });
        message.Property(m => m.Handler).HasMaxLength(100);
        message.Property(m => m.ProcessedAt).HasDefaultValueSql("now()");
    }
}
