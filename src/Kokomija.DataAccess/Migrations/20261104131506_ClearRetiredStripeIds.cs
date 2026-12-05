using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kokomija.Data.Migrations
{
    /// <summary>
    /// Customer and coupon ids from the Stripe account retired on 2026-10-31 mean nothing in the new account. A migration runs
    /// exactly once per database, after the deploy's backup and before the new build starts. Next, checkout makes new customers
    /// and StripeStartupSync links the coupons again.
    /// </summary>
    public partial class ClearRetiredStripeIds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE [AspNetUsers] SET [StripeCustomerId] = NULL
                WHERE [StripeCustomerId] IS NOT NULL AND [StripeCustomerId] <> '';
                """);

            migrationBuilder.Sql("""
                UPDATE [Coupons] SET [StripeCouponId] = NULL, [StripePromotionCodeId] = NULL
                WHERE ([StripeCouponId] IS NOT NULL AND [StripeCouponId] <> '')
                   OR ([StripePromotionCodeId] IS NOT NULL AND [StripePromotionCodeId] <> '');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The ids are gone and useless: nothing to bring back
        }
    }
}
