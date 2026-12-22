using System;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenKern.CrossCutting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ActiveWorkspaceMigrations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "proposal_id",
                table: "workspace_history",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "document_id",
                table: "workspace_history",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "target_issuer",
                table: "workspace_history",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "target_subject",
                table: "workspace_history",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<JsonElement>(
                name: "mappings",
                table: "definition_proposals",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "document_read_grants",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    issuer = table.Column<string>(type: "text", nullable: false),
                    subject = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_read_grants", x => new { x.workspace_id, x.issuer, x.subject, x.document_id });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "document_read_grants");

            migrationBuilder.DropColumn(
                name: "document_id",
                table: "workspace_history");

            migrationBuilder.DropColumn(
                name: "target_issuer",
                table: "workspace_history");

            migrationBuilder.DropColumn(
                name: "target_subject",
                table: "workspace_history");

            migrationBuilder.DropColumn(
                name: "mappings",
                table: "definition_proposals");

            migrationBuilder.AlterColumn<Guid>(
                name: "proposal_id",
                table: "workspace_history",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
