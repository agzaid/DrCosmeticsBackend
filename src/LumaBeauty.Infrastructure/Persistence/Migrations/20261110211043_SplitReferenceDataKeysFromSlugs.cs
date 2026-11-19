using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LumaBeauty.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Brands and categories stop being identified by their readable name. Their old id (a slug of the name:
    /// "botanica-haircare", "makeup") moves to a new <c>Slug</c> column, which is what the storefront keeps putting
    /// in its links and what a banner's call to action points at; the key becomes a minted <c>brand-…</c> /
    /// <c>cat-…</c> value that no rename can invalidate. Products are repointed at the new keys in the same
    /// transaction, so <c>Products.BrandId</c> and <c>Products.CategoryId</c> hold a key and not a name.
    /// </summary>
    public partial class SplitReferenceDataKeysFromSlugs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Slug",
                table: "Categories",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Slug",
                table: "Brands",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            // The old id was the slug. Keep it under its new name before minting keys, so every storefront link,
            // banner call to action and bookmark still resolves. EXEC, because the deployment script puts the whole
            // migration in one batch and a column added in that batch is not yet visible to the parser.
            migrationBuilder.Sql("EXEC(N'UPDATE [Brands] SET [Slug] = [Id]');");
            migrationBuilder.Sql("EXEC(N'UPDATE [Categories] SET [Slug] = [Id]');");

            // A primary key cannot move while a child row points at it, so the two foreign keys stand aside for the
            // swap and are put back immediately afterwards.
            migrationBuilder.DropForeignKey(name: "FK_Products_Brands_BrandId", table: "Products");
            migrationBuilder.DropForeignKey(name: "FK_Products_Categories_CategoryId", table: "Products");

            migrationBuilder.Sql(Remap("Brands", "BrandId", "brand", "@brandMap"));
            migrationBuilder.Sql(Remap("Categories", "CategoryId", "cat", "@categoryMap"));

            migrationBuilder.AddForeignKey(
                name: "FK_Products_Brands_BrandId",
                table: "Products",
                column: "BrandId",
                principalTable: "Brands",
                principalColumn: "Id",
                onDelete: ReferentialAction.NoAction);

            migrationBuilder.AddForeignKey(
                name: "FK_Products_Categories_CategoryId",
                table: "Products",
                column: "CategoryId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.NoAction);

            migrationBuilder.CreateIndex(
                name: "IX_Categories_Slug",
                table: "Categories",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Brands_Slug",
                table: "Brands",
                column: "Slug",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_Categories_Slug", table: "Categories");
            migrationBuilder.DropIndex(name: "IX_Brands_Slug", table: "Brands");

            migrationBuilder.DropForeignKey(name: "FK_Products_Brands_BrandId", table: "Products");
            migrationBuilder.DropForeignKey(name: "FK_Products_Categories_CategoryId", table: "Products");

            // Back to the slug as the key.
            migrationBuilder.Sql(
                """
                UPDATE p SET p.[BrandId] = b.[Slug] FROM [Products] p JOIN [Brands] b ON b.[Id] = p.[BrandId];
                UPDATE [Brands] SET [Id] = [Slug];
                UPDATE p SET p.[CategoryId] = c.[Slug] FROM [Products] p JOIN [Categories] c ON c.[Id] = p.[CategoryId];
                UPDATE [Categories] SET [Id] = [Slug];
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_Products_Brands_BrandId",
                table: "Products",
                column: "BrandId",
                principalTable: "Brands",
                principalColumn: "Id",
                onDelete: ReferentialAction.NoAction);

            migrationBuilder.AddForeignKey(
                name: "FK_Products_Categories_CategoryId",
                table: "Products",
                column: "CategoryId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.NoAction);

            migrationBuilder.DropColumn(name: "Slug", table: "Categories");
            migrationBuilder.DropColumn(name: "Slug", table: "Brands");
        }

        /// <summary>
        /// Mints one key per row of <paramref name="table"/> and moves the products over in the same breath. The map
        /// is a table variable rather than two correlated updates, because the new key has to be read back exactly as
        /// it was written (NEWID() in a correlated subquery would make a different one each time it is evaluated).
        /// Each call names its own variable: the idempotent deployment script puts both remaps in one batch.
        /// </summary>
        private static string Remap(string table, string productColumn, string prefix, string map) =>
            $"""
             DECLARE {map} TABLE (OldId nvarchar(64) PRIMARY KEY, NewId nvarchar(64) NOT NULL);
             INSERT INTO {map} (OldId, NewId)
             SELECT [Id], CONCAT('{prefix}-', LOWER(REPLACE(CONVERT(nvarchar(36), NEWID()), '-', ''))) FROM [{table}];

             UPDATE p SET p.[{productColumn}] = m.NewId
             FROM [Products] p JOIN {map} m ON m.OldId = p.[{productColumn}];

             UPDATE t SET t.[Id] = m.NewId
             FROM [{table}] t JOIN {map} m ON m.OldId = t.[Id];
             """;
    }
}
