using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenKern.CrossCutting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EditableDestinationConnections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "target_profile",
                table: "workspace_destination_bindings",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<string>(
                name: "protected_connection",
                table: "workspace_destination_bindings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "revision",
                table: "workspace_destination_bindings",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM workspace_destination_bindings WHERE target_profile IS NULL");

            migrationBuilder.DropColumn(
                name: "protected_connection",
                table: "workspace_destination_bindings");

            migrationBuilder.DropColumn(
                name: "revision",
                table: "workspace_destination_bindings");

            migrationBuilder.AlterColumn<string>(
                name: "target_profile",
                table: "workspace_destination_bindings",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);
        }
    }
}
