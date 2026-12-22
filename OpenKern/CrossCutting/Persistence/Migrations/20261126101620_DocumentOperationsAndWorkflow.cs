using System;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenKern.CrossCutting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DocumentOperationsAndWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "actor_evidence",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    issuer = table.Column<string>(type: "text", nullable: false),
                    subject = table.Column<string>(type: "text", nullable: false),
                    watched_claims = table.Column<JsonElement>(type: "jsonb", nullable: false),
                    matched_claims = table.Column<JsonElement>(type: "jsonb", nullable: false),
                    issued_at = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_actor_evidence", x => new { x.issuer, x.subject, x.workspace_id });
                });

            migrationBuilder.CreateTable(
                name: "document_history",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false),
                    transaction_id = table.Column<string>(type: "text", nullable: true),
                    from_state = table.Column<string>(type: "text", nullable: true),
                    to_state = table.Column<string>(type: "text", nullable: true),
                    actor_issuer = table.Column<string>(type: "text", nullable: false),
                    actor_subject = table.Column<string>(type: "text", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    fields = table.Column<JsonElement>(type: "jsonb", nullable: false),
                    changes = table.Column<JsonElement>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_document_history", x => new { x.workspace_id, x.document_id, x.revision });
                });

            migrationBuilder.CreateTable(
                name: "document_numbers",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "text", nullable: false),
                    type_id = table.Column<string>(type: "text", nullable: false),
                    prefix = table.Column<string>(type: "text", nullable: false),
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_numbers", x => new { x.workspace_id, x.number });
                });

            migrationBuilder.CreateTable(
                name: "document_receipts",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    issuer = table.Column<string>(type: "text", nullable: false),
                    subject = table.Column<string>(type: "text", nullable: false),
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_receipts", x => new { x.workspace_id, x.issuer, x.subject, x.request_id });
                });

            migrationBuilder.CreateTable(
                name: "document_unique_values",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type_id = table.Column<string>(type: "text", nullable: false),
                    rule = table.Column<int>(type: "integer", nullable: false),
                    value = table.Column<byte[]>(type: "bytea", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_unique_values", x => new { x.workspace_id, x.type_id, x.rule, x.value });
                });

            migrationBuilder.CreateTable(
                name: "documents",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type_id = table.Column<string>(type: "text", nullable: false),
                    number = table.Column<string>(type: "text", nullable: true),
                    state = table.Column<string>(type: "text", nullable: true),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    fields = table.Column<JsonElement>(type: "jsonb", nullable: false),
                    write_fence = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_documents", x => new { x.workspace_id, x.document_id });
                });

            migrationBuilder.CreateTable(
                name: "revision_notifications",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    destination = table.Column<string>(type: "text", nullable: false),
                    available_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    lease_id = table.Column<Guid>(type: "uuid", nullable: true),
                    acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_revision_notifications", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "transition_attempts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type_id = table.Column<string>(type: "text", nullable: false),
                    base_revision = table.Column<long>(type: "bigint", nullable: false),
                    transaction_id = table.Column<string>(type: "text", nullable: false),
                    source_state = table.Column<string>(type: "text", nullable: false),
                    target_state = table.Column<string>(type: "text", nullable: false),
                    issuer = table.Column<string>(type: "text", nullable: false),
                    subject = table.Column<string>(type: "text", nullable: false),
                    edits = table.Column<JsonElement>(type: "jsonb", nullable: true),
                    proposed_fields = table.Column<JsonElement>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    deadline = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<string>(type: "text", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_by_issuer = table.Column<string>(type: "text", nullable: true),
                    cancelled_by_subject = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_transition_attempts", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "transition_checks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    destination = table.Column<string>(type: "text", nullable: false),
                    accepted = table.Column<bool>(type: "boolean", nullable: false),
                    available_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    lease_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_transition_checks", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_document_number_sequence",
                table: "document_numbers",
                columns: new[] { "workspace_id", "type_id", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_document_unique_values_workspace_id_document_id_rule",
                table: "document_unique_values",
                columns: new[] { "workspace_id", "document_id", "rule" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_revision_notifications_available_at",
                table: "revision_notifications",
                column: "available_at",
                filter: "acknowledged_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_revision_notifications_workspace_id_document_id_destination~",
                table: "revision_notifications",
                columns: new[] { "workspace_id", "document_id", "destination", "revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_transition_attempts_deadline",
                table: "transition_attempts",
                column: "deadline",
                filter: "status = 'pending' AND deadline IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_transition_attempts_workspace_id_document_id",
                table: "transition_attempts",
                columns: new[] { "workspace_id", "document_id" },
                unique: true,
                filter: "status = 'pending'");

            migrationBuilder.CreateIndex(
                name: "IX_transition_checks_attempt_id_destination",
                table: "transition_checks",
                columns: new[] { "attempt_id", "destination" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_transition_checks_available_at",
                table: "transition_checks",
                column: "available_at",
                filter: "NOT accepted");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "actor_evidence");

            migrationBuilder.DropTable(
                name: "document_history");

            migrationBuilder.DropTable(
                name: "document_numbers");

            migrationBuilder.DropTable(
                name: "document_receipts");

            migrationBuilder.DropTable(
                name: "document_unique_values");

            migrationBuilder.DropTable(
                name: "documents");

            migrationBuilder.DropTable(
                name: "revision_notifications");

            migrationBuilder.DropTable(
                name: "transition_attempts");

            migrationBuilder.DropTable(
                name: "transition_checks");
        }
    }
}
