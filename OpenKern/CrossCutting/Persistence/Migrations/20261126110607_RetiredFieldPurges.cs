using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenKern.CrossCutting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RetiredFieldPurges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "field_id",
                table: "workspace_history",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "purge_request_id",
                table: "workspace_history",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "type_id",
                table: "workspace_history",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "previous_read_roles",
                table: "workspace_history",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "read_roles",
                table: "workspace_history",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "proposed_field_ids",
                table: "transition_attempts",
                type: "text[]",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE transition_attempts AS attempt
                SET proposed_field_ids = ARRAY(SELECT jsonb_object_keys(attempt.proposed_fields))
                WHERE attempt.proposed_fields IS NOT NULL;
                """);

            // Earlier releases prohibited field and type removal. The type at upgrade therefore
            // includes every possible input of a completed legacy check, even after edits to its definition.
            migrationBuilder.Sql("""
                UPDATE transition_attempts AS attempt
                SET proposed_field_ids = ARRAY(SELECT jsonb_object_keys(
                    version.definition -> 'documentTypes' -> attempt.type_id -> 'fields'))
                FROM active_definitions AS active
                JOIN definition_versions AS version USING (workspace_id, version)
                WHERE active.workspace_id = attempt.workspace_id AND attempt.status = 'declined'
                  AND attempt.proposed_field_ids IS NULL
                  AND version.definition -> 'documentTypes' ? attempt.type_id;
                """);

            migrationBuilder.AddColumn<bool>(
                name: "has_erased_changes",
                table: "document_history",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "field_purge_requests",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    type_id = table.Column<string>(type: "text", nullable: false),
                    field_id = table.Column<string>(type: "text", nullable: false),
                    requested_by_issuer = table.Column<string>(type: "text", nullable: false),
                    requested_by_subject = table.Column<string>(type: "text", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    executed_by_issuer = table.Column<string>(type: "text", nullable: true),
                    executed_by_subject = table.Column<string>(type: "text", nullable: true),
                    executed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_field_purge_requests", x => new { x.workspace_id, x.id });
                });

            migrationBuilder.CreateTable(
                name: "retired_fields",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type_id = table.Column<string>(type: "text", nullable: false),
                    field_id = table.Column<string>(type: "text", nullable: false),
                    label = table.Column<string>(type: "text", nullable: false),
                    read_roles = table.Column<string[]>(type: "text[]", nullable: false),
                    target_type = table.Column<string>(type: "text", nullable: true),
                    retired_version = table.Column<int>(type: "integer", nullable: false),
                    purged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_retired_fields", x => new { x.workspace_id, x.type_id, x.field_id });
                });

            migrationBuilder.CreateIndex(
                name: "IX_field_purge_requests_workspace_id_type_id_field_id",
                table: "field_purge_requests",
                columns: new[] { "workspace_id", "type_id", "field_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "previous_read_roles",
                table: "workspace_history");

            migrationBuilder.DropColumn(
                name: "read_roles",
                table: "workspace_history");

            migrationBuilder.DropColumn(
                name: "has_erased_changes",
                table: "document_history");

            migrationBuilder.DropTable(
                name: "field_purge_requests");

            migrationBuilder.DropTable(
                name: "retired_fields");

            migrationBuilder.DropColumn(
                name: "field_id",
                table: "workspace_history");

            migrationBuilder.DropColumn(
                name: "purge_request_id",
                table: "workspace_history");

            migrationBuilder.DropColumn(
                name: "type_id",
                table: "workspace_history");

            migrationBuilder.DropColumn(
                name: "proposed_field_ids",
                table: "transition_attempts");
        }
    }
}
