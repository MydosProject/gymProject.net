using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NO23.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class BusinessRuleFixes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "MustChangePassword",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Stock can no longer go below zero; bring any older negative value back to zero first.
            migrationBuilder.Sql("""
                UPDATE "ShopProducts" SET "StockQuantity" = 0 WHERE "StockQuantity" < 0;
                UPDATE "ShopProductVariants" SET "StockQuantity" = 0 WHERE "StockQuantity" < 0;
                """);

            // A package now runs to the end of its last day (23:59:59 in Istanbul, UTC+3 all year).
            // Existing end times keep their date and move to the end of that day. Not undone by Down:
            // the original times of day are not needed and only shortened the last day.
            migrationBuilder.Sql("""
                UPDATE "MemberProfiles"
                SET "MembershipEndsAtUtc" =
                    ((("MembershipEndsAtUtc" AT TIME ZONE 'UTC') + INTERVAL '3 hours')::date + TIME '20:59:59') AT TIME ZONE 'UTC'
                WHERE "MembershipEndsAtUtc" IS NOT NULL;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ShopProductVariants_StockQuantity_NotNegative",
                table: "ShopProductVariants",
                sql: "\"StockQuantity\" >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ShopProducts_StockQuantity_NotNegative",
                table: "ShopProducts",
                sql: "\"StockQuantity\" >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ShopProductVariants_StockQuantity_NotNegative",
                table: "ShopProductVariants");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ShopProducts_StockQuantity_NotNegative",
                table: "ShopProducts");

            migrationBuilder.DropColumn(
                name: "MustChangePassword",
                table: "AspNetUsers");
        }
    }
}
