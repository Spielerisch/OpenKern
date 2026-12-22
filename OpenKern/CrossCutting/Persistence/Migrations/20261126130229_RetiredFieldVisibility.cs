using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenKern.CrossCutting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RetiredFieldVisibility : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "read_states",
                table: "retired_fields",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "show_restricted_ids",
                table: "retired_fields",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "read_states",
                table: "retired_fields");

            migrationBuilder.DropColumn(
                name: "show_restricted_ids",
                table: "retired_fields");
        }
    }
}
