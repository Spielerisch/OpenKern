using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenKern.CrossCutting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ArchivedActionReceiptState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "archived_state_digest",
                table: "document_receipts",
                type: "bytea",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "archived_state_digest",
                table: "document_receipts");
        }
    }
}
