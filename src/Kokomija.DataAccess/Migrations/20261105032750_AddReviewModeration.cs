using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kokomija.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddReviewModeration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RejectReason",
                table: "ProductReviews",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReviewedAt",
                table: "ProductReviews",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReviewedBy",
                table: "ProductReviews",
                type: "nvarchar(450)",
                maxLength: 450,
                nullable: true);

            // 1 is Approved: reviews already on the site stay published, and so does anything the previous build writes while
            // this deploy runs. The model has no default on purpose: Pending is 0, and with a default EF would leave it out.
            migrationBuilder.AddColumn<int>(
                name: "Status",
                table: "ProductReviews",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.Sql("UPDATE ProductReviews SET Status = 2 WHERE IsVisible = 0;");

            migrationBuilder.CreateIndex(
                name: "IX_ProductReviews_Status",
                table: "ProductReviews",
                column: "Status");

            // Guarded like the Checkout Session index: rows that break it can't stop a deploy, and customers' words are never deleted
            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT 1 FROM ProductReviews GROUP BY ProductId, UserId HAVING COUNT(*) > 1)
                    CREATE UNIQUE INDEX UX_ProductReviews_Product_User ON ProductReviews (ProductId, UserId);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS UX_ProductReviews_Product_User ON ProductReviews;");

            migrationBuilder.DropIndex(
                name: "IX_ProductReviews_Status",
                table: "ProductReviews");

            migrationBuilder.DropColumn(
                name: "RejectReason",
                table: "ProductReviews");

            migrationBuilder.DropColumn(
                name: "ReviewedAt",
                table: "ProductReviews");

            migrationBuilder.DropColumn(
                name: "ReviewedBy",
                table: "ProductReviews");

            migrationBuilder.DropColumn(
                name: "Status",
                table: "ProductReviews");
        }
    }
}
