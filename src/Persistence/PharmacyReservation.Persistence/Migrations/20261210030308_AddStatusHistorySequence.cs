using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PharmacyReservation.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStatusHistorySequence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Sequence",
                schema: "orders",
                table: "OrderStatusHistory",
                type: "int",
                nullable: false,
                defaultValue: 0);

            // Number the existing entries by time. Only Expired -> Refunding was ever written with equal timestamps.
            migrationBuilder.Sql("""
                WITH ordered AS (
                    SELECT [Sequence],
                           ROW_NUMBER() OVER (
                               PARTITION BY [OrderId]
                               ORDER BY [ChangedAt], CASE WHEN [NewStatus] = N'Refunding' THEN 1 ELSE 0 END) - 1 AS [Position]
                    FROM [orders].[OrderStatusHistory]
                )
                UPDATE ordered SET [Sequence] = [Position];
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Sequence",
                schema: "orders",
                table: "OrderStatusHistory");
        }
    }
}
