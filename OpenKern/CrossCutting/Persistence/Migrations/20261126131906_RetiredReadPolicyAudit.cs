using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenKern.CrossCutting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RetiredReadPolicyAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "previous_read_states",
                table: "workspace_history",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "previous_show_restricted_ids",
                table: "workspace_history",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "read_states",
                table: "workspace_history",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "show_restricted_ids",
                table: "workspace_history",
                type: "boolean",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "previous_read_states",
                table: "workspace_history");

            migrationBuilder.DropColumn(
                name: "previous_show_restricted_ids",
                table: "workspace_history");

            migrationBuilder.DropColumn(
                name: "read_states",
                table: "workspace_history");

            migrationBuilder.DropColumn(
                name: "show_restricted_ids",
                table: "workspace_history");
        }
    }
}
