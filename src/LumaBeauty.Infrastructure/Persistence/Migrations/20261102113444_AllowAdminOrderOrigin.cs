using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LumaBeauty.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AllowAdminOrderOrigin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_Origin",
                table: "Orders");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_Origin",
                table: "Orders",
                sql: "[Origin] IN ('Customer','Guest','LegacyImport','Admin')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Orders_Origin",
                table: "Orders");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Orders_Origin",
                table: "Orders",
                sql: "[Origin] IN ('Customer','Guest','LegacyImport')");
        }
    }
}
