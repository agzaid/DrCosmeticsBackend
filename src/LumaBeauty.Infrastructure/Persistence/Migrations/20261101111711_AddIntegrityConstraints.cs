using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LumaBeauty.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddIntegrityConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_CancelledIsUncollected",
                table: "Orders",
                sql: "NOT ([Status] = 'Cancelled' AND [PaymentStatus] = 'Collected')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_DiscountWithinSubtotal",
                table: "Orders",
                sql: "[DiscountAmount] <= [Subtotal]");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_Origin",
                table: "Orders",
                sql: "[Origin] IN ('Customer','Guest','LegacyImport')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_PaymentCollection",
                table: "Orders",
                sql: "([PaymentStatus] = 'Collected' AND [PaymentCollectedAmount] IS NOT NULL AND [PaymentCollectedAtUtc] IS NOT NULL AND [PaymentCollectedBy] IS NOT NULL AND [PaymentCollectedAmount] = [Total]) OR ([PaymentStatus] = 'Unpaid' AND [PaymentCollectedAmount] IS NULL AND [PaymentCollectedAtUtc] IS NULL AND [PaymentCollectedBy] IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_PaymentStatus",
                table: "Orders",
                sql: "[PaymentStatus] IN ('Unpaid','Collected')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_Status",
                table: "Orders",
                sql: "[Status] IN ('Pending','Confirmed','Shipped','Delivered','Cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_StockRestoredOnlyWhenCancelled",
                table: "Orders",
                sql: "[StockRestored] = 0 OR [Status] = 'Cancelled'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_TotalArithmetic",
                table: "Orders",
                sql: "[Total] = [Subtotal] - [DiscountAmount] + [DeliveryFee]");

            migrationBuilder.CreateIndex(
                name: "IX_OrderItems_VariantId",
                table: "OrderItems",
                column: "VariantId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DiscountCodes_UsageWithinLimit",
                table: "DiscountCodes",
                sql: "[UsageLimit] = 0 OR [CurrentUsage] <= [UsageLimit]");

            migrationBuilder.AddForeignKey(
                name: "FK_OrderItems_ProductVariants_VariantId",
                table: "OrderItems",
                column: "VariantId",
                principalTable: "ProductVariants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_OrderItems_Products_ProductId",
                table: "OrderItems",
                column: "ProductId",
                principalTable: "Products",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_OrderItems_ProductVariants_VariantId",
                table: "OrderItems");

            migrationBuilder.DropForeignKey(
                name: "FK_OrderItems_Products_ProductId",
                table: "OrderItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_CancelledIsUncollected",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_DiscountWithinSubtotal",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_Origin",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_PaymentCollection",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_PaymentStatus",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_Status",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_StockRestoredOnlyWhenCancelled",
                table: "Orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_TotalArithmetic",
                table: "Orders");

            migrationBuilder.DropIndex(
                name: "IX_OrderItems_VariantId",
                table: "OrderItems");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DiscountCodes_UsageWithinLimit",
                table: "DiscountCodes");
        }
    }
}
