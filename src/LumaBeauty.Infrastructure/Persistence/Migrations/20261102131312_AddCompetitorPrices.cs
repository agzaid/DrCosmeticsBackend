using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LumaBeauty.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompetitorPrices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CompetitorPrices",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    VariantId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Url = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    Price = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "nvarchar(3)", maxLength: 3, nullable: true),
                    Strategy = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Engine = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    PageTitle = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ReadAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AppliedPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    AppliedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    AppliedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompetitorPrices", x => x.Id);
                    table.CheckConstraint("CK_CompetitorPrices_Applied", "([AppliedPrice] IS NULL AND [AppliedAtUtc] IS NULL AND [AppliedBy] IS NULL) OR ([AppliedPrice] > 0 AND [AppliedAtUtc] IS NOT NULL AND [AppliedBy] IS NOT NULL)");
                    table.CheckConstraint("CK_CompetitorPrices_Currency", "[Currency] IS NULL OR LEN([Currency]) = 3");
                    table.CheckConstraint("CK_CompetitorPrices_Price", "[Price] > 0");
                    table.ForeignKey(
                        name: "FK_CompetitorPrices_ProductVariants_VariantId",
                        column: x => x.VariantId,
                        principalTable: "ProductVariants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CompetitorLinks",
                columns: table => new
                {
                    VariantId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Url = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastCheckedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    LastPriceId = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompetitorLinks", x => x.VariantId);
                    table.CheckConstraint("CK_CompetitorLinks_Url", "LEN([Url]) > 0");
                    table.ForeignKey(
                        name: "FK_CompetitorLinks_CompetitorPrices_LastPriceId",
                        column: x => x.LastPriceId,
                        principalTable: "CompetitorPrices",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_CompetitorLinks_ProductVariants_VariantId",
                        column: x => x.VariantId,
                        principalTable: "ProductVariants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CompetitorLinks_LastPriceId",
                table: "CompetitorLinks",
                column: "LastPriceId");

            migrationBuilder.CreateIndex(
                name: "IX_CompetitorPrices_VariantId_ReadAtUtc",
                table: "CompetitorPrices",
                columns: new[] { "VariantId", "ReadAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CompetitorLinks");

            migrationBuilder.DropTable(
                name: "CompetitorPrices");
        }
    }
}
