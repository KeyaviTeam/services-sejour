using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Atoo.StayServices.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CarteDesServices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "awaiting_guest_approval",
                table: "service_request",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "billed_at",
                table: "service_request",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "billing_attempts",
                table: "service_request",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "billing_error",
                table: "service_request",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "billing_next_attempt_at",
                table: "service_request",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "billing_status",
                table: "service_request",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "guest_approved_at",
                table: "service_request",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "guest_note",
                table: "service_request",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "origin",
                table: "service_request",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "Free");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "requested_for",
                table: "service_request",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "backoffice_access",
                columns: table => new
                {
                    subject = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    permissions = table.Column<string[]>(type: "text[]", nullable: false),
                    revoked = table.Column<bool>(type: "boolean", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_backoffice_access", x => x.subject);
                    table.CheckConstraint("ck_backoffice_access_revision", "revision >= 0");
                });

            migrationBuilder.CreateTable(
                name: "menu_initialization",
                columns: table => new
                {
                    establishment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    initialized_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_menu_initialization", x => x.establishment_id);
                });

            migrationBuilder.CreateTable(
                name: "menu_item",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    establishment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    template_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    section = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    category = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    description = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    price_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    price = table.Column<decimal>(type: "numeric(12,0)", precision: 12, scale: 0, nullable: true),
                    suggested_price = table.Column<decimal>(type: "numeric(12,0)", precision: 12, scale: 0, nullable: true),
                    delay_minutes = table.Column<int>(type: "integer", nullable: true),
                    on_booking = table.Column<bool>(type: "boolean", nullable: false),
                    available_from = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    available_to = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    max_quantity = table.Column<int>(type: "integer", nullable: false),
                    team = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    offered = table.Column<bool>(type: "boolean", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_menu_item", x => x.id);
                    table.CheckConstraint("ck_menu_item_max_quantity", "max_quantity BETWEEN 1 AND 20");
                    table.CheckConstraint("ck_menu_item_price", "price IS NULL OR price > 0");
                });

            migrationBuilder.CreateTable(
                name: "menu_template_item",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    section = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    category = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    description = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    price_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    suggested_price = table.Column<decimal>(type: "numeric(12,0)", precision: 12, scale: 0, nullable: true),
                    delay_minutes = table.Column<int>(type: "integer", nullable: true),
                    on_booking = table.Column<bool>(type: "boolean", nullable: false),
                    available_from = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    available_to = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    max_quantity = table.Column<int>(type: "integer", nullable: false),
                    team = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    default_offered = table.Column<bool>(type: "boolean", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_menu_template_item", x => x.id);
                    table.CheckConstraint("ck_menu_template_item_max_quantity", "max_quantity BETWEEN 1 AND 20");
                    table.CheckConstraint("ck_menu_template_item_price", "suggested_price IS NULL OR suggested_price > 0");
                });

            migrationBuilder.CreateTable(
                name: "outbox_events",
                columns: table => new
                {
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    exchange = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    routing_key = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    published_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outbox_events", x => x.message_id);
                    table.CheckConstraint("ck_outbox_attempts", "attempts >= 0");
                });

            migrationBuilder.CreateTable(
                name: "service_request_line",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    menu_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(12,0)", precision: 12, scale: 0, nullable: true),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_request_line", x => x.id);
                    table.CheckConstraint("ck_service_request_line_price", "unit_price IS NULL OR unit_price >= 0");
                    table.CheckConstraint("ck_service_request_line_quantity", "quantity BETWEEN 1 AND 20");
                    table.ForeignKey(
                        name: "fk_service_request_line_service_requests_service_request_id",
                        column: x => x.service_request_id,
                        principalTable: "service_request",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_service_request_billing_next_attempt_at",
                table: "service_request",
                column: "billing_next_attempt_at",
                filter: "billing_status = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "ix_menu_item_establishment_id_position",
                table: "menu_item",
                columns: new[] { "establishment_id", "position" });

            migrationBuilder.CreateIndex(
                name: "ix_menu_template_item_position",
                table: "menu_template_item",
                column: "position");

            migrationBuilder.CreateIndex(
                name: "ix_outbox_events_created_at",
                table: "outbox_events",
                column: "created_at",
                filter: "published_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_service_request_line_service_request_id",
                table: "service_request_line",
                column: "service_request_id");

            // Carte de départ d'ATOO : copiée chez chaque hôtel à la première
            // ouverture de sa carte. Prix conseillés seulement : l'hôtel met les siens.
            migrationBuilder.Sql("""
                INSERT INTO menu_template_item
                    (id, section, category, name, description, price_kind, suggested_price, delay_minutes, on_booking,
                     available_from, available_to, max_quantity, team, default_offered, position, updated_at)
                VALUES
                    ('0193a000-0000-7000-8000-000000000001', 'Restauration', 'RoomService', 'Petit-déjeuner continental', 'Boisson chaude, jus, viennoiseries, fruits', 'Fixed', 5000, 20, FALSE, '06:30'::time, '10:30'::time, 6, 'Cuisine', TRUE, 1, now()),
                    ('0193a000-0000-7000-8000-000000000002', 'Restauration', 'RoomService', 'Eau minérale 1,5 L', 'Livrée fraîche en chambre', 'Fixed', 1000, 10, FALSE, NULL::time, NULL::time, 10, 'Réception', TRUE, 2, now()),
                    ('0193a000-0000-7000-8000-000000000003', 'Restauration', 'RoomService', 'Plat du jour', 'Selon la carte du restaurant', 'Fixed', 6500, 35, FALSE, '11:30'::time, '22:00'::time, 6, 'Cuisine', TRUE, 3, now()),
                    ('0193a000-0000-7000-8000-000000000004', 'Restauration', 'RoomService', 'Boissons fraîches', 'Soda, jus de fruits, bière locale', 'Fixed', 1500, 15, FALSE, NULL::time, NULL::time, 10, 'Réception', FALSE, 4, now()),
                    ('0193a000-0000-7000-8000-000000000005', 'Ménage et linge', 'Housekeeping', 'Ménage supplémentaire', 'En plus du ménage quotidien', 'Free', NULL, 60, FALSE, '08:00'::time, '18:00'::time, 1, 'Ménage', TRUE, 5, now()),
                    ('0193a000-0000-7000-8000-000000000006', 'Ménage et linge', 'Housekeeping', 'Serviettes propres', 'Jeu complet', 'Free', NULL, 20, FALSE, NULL::time, NULL::time, 4, 'Ménage', TRUE, 6, now()),
                    ('0193a000-0000-7000-8000-000000000007', 'Ménage et linge', 'Housekeeping', 'Blanchisserie', 'Lavé, repassé, rendu le lendemain', 'OnRequest', NULL, NULL, FALSE, '08:00'::time, '17:00'::time, 1, 'Ménage', FALSE, 7, now()),
                    ('0193a000-0000-7000-8000-000000000008', 'Transport', 'Activity', 'Navette aéroport', 'Aller simple, jusqu’à 3 personnes', 'Fixed', 15000, NULL, TRUE, NULL::time, NULL::time, 2, 'Réception', TRUE, 8, now()),
                    ('0193a000-0000-7000-8000-000000000009', 'Transport', 'Activity', 'Taxi à la demande', 'Appelé par la réception, course payée au chauffeur', 'Free', NULL, 15, FALSE, NULL::time, NULL::time, 1, 'Réception', FALSE, 9, now()),
                    ('0193a000-0000-7000-8000-000000000010', 'Bien-être', 'Activity', 'Massage 30 minutes', 'En chambre ou au spa de l’hôtel', 'Fixed', 20000, NULL, TRUE, '09:00'::time, '20:00'::time, 2, NULL, FALSE, 10, now());
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "backoffice_access");

            migrationBuilder.DropTable(
                name: "menu_initialization");

            migrationBuilder.DropTable(
                name: "menu_item");

            migrationBuilder.DropTable(
                name: "menu_template_item");

            migrationBuilder.DropTable(
                name: "outbox_events");

            migrationBuilder.DropTable(
                name: "service_request_line");

            migrationBuilder.DropIndex(
                name: "ix_service_request_billing_next_attempt_at",
                table: "service_request");

            migrationBuilder.DropColumn(
                name: "awaiting_guest_approval",
                table: "service_request");

            migrationBuilder.DropColumn(
                name: "billed_at",
                table: "service_request");

            migrationBuilder.DropColumn(
                name: "billing_attempts",
                table: "service_request");

            migrationBuilder.DropColumn(
                name: "billing_error",
                table: "service_request");

            migrationBuilder.DropColumn(
                name: "billing_next_attempt_at",
                table: "service_request");

            migrationBuilder.DropColumn(
                name: "billing_status",
                table: "service_request");

            migrationBuilder.DropColumn(
                name: "guest_approved_at",
                table: "service_request");

            migrationBuilder.DropColumn(
                name: "guest_note",
                table: "service_request");

            migrationBuilder.DropColumn(
                name: "origin",
                table: "service_request");

            migrationBuilder.DropColumn(
                name: "requested_for",
                table: "service_request");
        }
    }
}
