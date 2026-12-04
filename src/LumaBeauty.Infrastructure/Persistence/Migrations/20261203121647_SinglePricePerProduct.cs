using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LumaBeauty.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// A product has one price. Every variant now takes the product's price on every save, so the variants already in
    /// the database are brought to it once: a product's variants that were priced apart (a 30 ml and a 50 ml, say)
    /// all take the product's own price, which is the lowest one unless someone set it otherwise.
    /// </summary>
    public partial class SinglePricePerProduct : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE v
                SET v.Price = p.Price, v.UpdatedAtUtc = SYSUTCDATETIME()
                FROM ProductVariants AS v
                INNER JOIN Products AS p ON p.Id = v.ProductId
                WHERE v.Price <> p.Price;
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The earlier per-variant prices are not kept, so there is nothing to put back.
        }
    }
}
