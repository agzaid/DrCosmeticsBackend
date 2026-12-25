using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LumaBeauty.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCodWatchlist : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CodWatchAlerts",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OrderId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    OrderNumber = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    WatchEntryId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CustomerId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    CustomerEmail = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    CustomerName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Phone = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    MatchedBy = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Total = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReadAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ReadBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CodWatchAlerts", x => x.Id);
                    table.CheckConstraint("CK_CodWatchAlerts_MatchedBy", "[MatchedBy] IN ('account', 'phone', 'both')");
                    table.CheckConstraint("CK_CodWatchAlerts_Reason", "[Reason] IN ('FakeOrder', 'RefusedDelivery', 'NotReceived', 'Other')");
                });

            migrationBuilder.CreateTable(
                name: "CodWatchEntries",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CustomerId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    CustomerEmail = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    CustomerName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Phone = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    NormalizedPhone = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true, collation: "Latin1_General_100_BIN2"),
                    Reason = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    SourceOrderId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    SourceOrderNumber = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CodWatchEntries", x => x.Id);
                    table.CheckConstraint("CK_CodWatchEntries_Identifier", "[CustomerId] IS NOT NULL OR [NormalizedPhone] IS NOT NULL");
                    table.CheckConstraint("CK_CodWatchEntries_Reason", "[Reason] IN ('FakeOrder', 'RefusedDelivery', 'NotReceived', 'Other')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_CodWatchAlerts_OrderId",
                table: "CodWatchAlerts",
                column: "OrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CodWatchAlerts_ReadAtUtc_CreatedAtUtc",
                table: "CodWatchAlerts",
                columns: new[] { "ReadAtUtc", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CodWatchAlerts_WatchEntryId",
                table: "CodWatchAlerts",
                column: "WatchEntryId");

            migrationBuilder.CreateIndex(
                name: "IX_CodWatchEntries_CreatedAtUtc",
                table: "CodWatchEntries",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_CodWatchEntries_CustomerId",
                table: "CodWatchEntries",
                column: "CustomerId",
                filter: "[CustomerId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CodWatchEntries_NormalizedPhone",
                table: "CodWatchEntries",
                column: "NormalizedPhone",
                unique: true,
                filter: "[NormalizedPhone] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CodWatchAlerts");

            migrationBuilder.DropTable(
                name: "CodWatchEntries");
        }
    }
}
