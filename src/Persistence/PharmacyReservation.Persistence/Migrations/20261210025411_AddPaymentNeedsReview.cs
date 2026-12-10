using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PharmacyReservation.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentNeedsReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "NeedsReview",
                schema: "payments",
                table: "Payments",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "NeedsReview",
                schema: "payments",
                table: "Payments");
        }
    }
}
