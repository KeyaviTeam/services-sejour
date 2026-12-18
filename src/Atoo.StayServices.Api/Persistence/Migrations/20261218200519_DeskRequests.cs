using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Atoo.StayServices.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DeskRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "created_by_employee_id",
                table: "service_request",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "created_by_employee_id",
                table: "service_request");
        }
    }
}
