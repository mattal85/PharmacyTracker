using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PharmacyReservation.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOrderRequestHash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RequestHash",
                schema: "orders",
                table: "Orders",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RequestHash",
                schema: "orders",
                table: "Orders");
        }
    }
}
