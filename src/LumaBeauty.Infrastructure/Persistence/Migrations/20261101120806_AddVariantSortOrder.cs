using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LumaBeauty.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddVariantSortOrder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SortOrder",
                table: "ProductVariants",
                type: "int",
                nullable: false,
                defaultValue: 0);

            // Existing variants keep a stable, sensible order: their position by id within each product
            // (for the imported catalog that is the order of the prototype data). The statement runs through EXEC
            // so that, in the idempotent script, it is compiled after the column above exists.
            migrationBuilder.Sql(
                """
                EXEC(N'
                UPDATE variant
                SET SortOrder = ranked.Position
                FROM ProductVariants AS variant
                JOIN (
                    SELECT Id, ROW_NUMBER() OVER (PARTITION BY ProductId ORDER BY Id) - 1 AS Position
                    FROM ProductVariants
                ) AS ranked ON ranked.Id = variant.Id')
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SortOrder",
                table: "ProductVariants");
        }
    }
}
