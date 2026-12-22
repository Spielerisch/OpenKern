using System;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenKern.CrossCutting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OperationalWebhookDelivery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_revision_notifications_available_at",
                table: "revision_notifications");

            migrationBuilder.AddColumn<JsonElement>(
                name: "delivery",
                table: "workspace_history",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_failed_at",
                table: "revision_notifications",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "skipped_at",
                table: "revision_notifications",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "workspace_destination_bindings",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    target_profile = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_workspace_destination_bindings", x => new { x.workspace_id, x.name });
                });

            migrationBuilder.CreateIndex(
                name: "IX_revision_notifications_available_at",
                table: "revision_notifications",
                column: "available_at",
                filter: "acknowledged_at IS NULL AND skipped_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "workspace_destination_bindings");

            migrationBuilder.DropIndex(
                name: "IX_revision_notifications_available_at",
                table: "revision_notifications");

            migrationBuilder.DropColumn(
                name: "delivery",
                table: "workspace_history");

            migrationBuilder.DropColumn(
                name: "last_failed_at",
                table: "revision_notifications");

            migrationBuilder.DropColumn(
                name: "skipped_at",
                table: "revision_notifications");

            migrationBuilder.CreateIndex(
                name: "IX_revision_notifications_available_at",
                table: "revision_notifications",
                column: "available_at",
                filter: "acknowledged_at IS NULL");
        }
    }
}
