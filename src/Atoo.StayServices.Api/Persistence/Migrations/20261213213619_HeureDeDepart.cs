using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Atoo.StayServices.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HeureDeDepart : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "departure_at",
                table: "stays",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "departure_lapsed",
                table: "stays",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "departure_at",
                table: "stays");

            migrationBuilder.DropColumn(
                name: "departure_lapsed",
                table: "stays");
        }
    }
}
