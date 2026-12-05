using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kokomija.Data.Migrations
{
    /// <inheritdoc />
    public partial class Phase1MoneySafety : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The HasData seeds use DateTime.UtcNow, so EF also scaffolded timestamp-only UpdateData calls here.
            // They were removed: this migration only adds what Phase 1 needs.

            migrationBuilder.AddColumn<decimal>(
                name: "ReversedCommission",
                table: "DeveloperEarnings",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "PackQuantityId",
                table: "Carts",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Carts_PackQuantityId",
                table: "Carts",
                column: "PackQuantityId");

            migrationBuilder.AddForeignKey(
                name: "FK_Carts_PackQuantities_PackQuantityId",
                table: "Carts",
                column: "PackQuantityId",
                principalTable: "PackQuantities",
                principalColumn: "Id");

            // One order per Checkout Session. Migrations run at app start, so a database that already holds a
            // duplicate (from the old success-page race) must not stop the site: then the plain index stays and
            // OrderFulfillmentService's own existence check keeps guarding.
            migrationBuilder.Sql(@"
IF NOT EXISTS (
    SELECT 1 FROM [Orders]
    WHERE [StripeCheckoutSessionId] IS NOT NULL
    GROUP BY [StripeCheckoutSessionId]
    HAVING COUNT(*) > 1)
BEGIN
    DROP INDEX [IX_Orders_StripeCheckoutSessionId] ON [Orders];
    CREATE UNIQUE INDEX [IX_Orders_StripeCheckoutSessionId] ON [Orders] ([StripeCheckoutSessionId])
        WHERE [StripeCheckoutSessionId] IS NOT NULL;
END
ELSE
    PRINT 'Duplicate StripeCheckoutSessionId values found: kept the non-unique index.';
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Carts_PackQuantities_PackQuantityId",
                table: "Carts");

            migrationBuilder.DropIndex(
                name: "IX_Carts_PackQuantityId",
                table: "Carts");

            migrationBuilder.DropColumn(
                name: "ReversedCommission",
                table: "DeveloperEarnings");

            migrationBuilder.DropColumn(
                name: "PackQuantityId",
                table: "Carts");

            migrationBuilder.Sql(@"
DROP INDEX [IX_Orders_StripeCheckoutSessionId] ON [Orders];
CREATE INDEX [IX_Orders_StripeCheckoutSessionId] ON [Orders] ([StripeCheckoutSessionId]);
");
        }
    }
}
