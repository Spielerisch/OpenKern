using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenKern.CrossCutting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkspaceRoleAssignments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "role_id",
                table: "workspace_history",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "workspace_role_assignments",
                columns: table => new
                {
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    issuer = table.Column<string>(type: "text", nullable: false),
                    subject = table.Column<string>(type: "text", nullable: false),
                    role_id = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_workspace_role_assignments", x => new { x.workspace_id, x.issuer, x.subject, x.role_id });
                });

            migrationBuilder.CreateIndex(
                name: "IX_workspace_role_assignments_workspace_id_role_id",
                table: "workspace_role_assignments",
                columns: new[] { "workspace_id", "role_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "workspace_role_assignments");

            migrationBuilder.DropColumn(
                name: "role_id",
                table: "workspace_history");
        }
    }
}
