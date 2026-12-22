using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenKern.CrossCutting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ArchivedRecordErasure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "document_number",
                table: "workspace_history",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "on_target_delete",
                table: "retired_fields",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "deleted_documents",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type_id = table.Column<string>(type: "text", nullable: false),
                    number = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_deleted_documents", x => new { x.workspace_id, x.document_id });
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "deleted_documents");

            migrationBuilder.DropColumn(
                name: "document_number",
                table: "workspace_history");

            migrationBuilder.DropColumn(
                name: "on_target_delete",
                table: "retired_fields");
        }
    }
}
