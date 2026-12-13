using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LumaBeauty.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBeautySessionsAndAttribution : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SessionId",
                schema: "beauty",
                table: "Recommendations",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "AddedToCartAtUtc",
                schema: "beauty",
                table: "RecommendationItems",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "BeautyRecommendationId",
                table: "Orders",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AssistantSessions",
                schema: "beauty",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    GuestSessionId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Language = table.Column<string>(type: "nvarchar(5)", maxLength: 5, nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RecommendationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssistantSessions", x => x.Id);
                    table.CheckConstraint("CK_AssistantSessions_Owner", "([OwnerUserId] IS NOT NULL AND [GuestSessionId] IS NULL) OR ([OwnerUserId] IS NULL AND [GuestSessionId] IS NOT NULL)");
                });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_BeautyRecommendationId",
                table: "Orders",
                column: "BeautyRecommendationId");

            migrationBuilder.CreateIndex(
                name: "IX_AssistantSessions_CompletedAtUtc",
                schema: "beauty",
                table: "AssistantSessions",
                column: "CompletedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AssistantSessions_RecommendationId",
                schema: "beauty",
                table: "AssistantSessions",
                column: "RecommendationId");

            migrationBuilder.CreateIndex(
                name: "IX_AssistantSessions_StartedAtUtc",
                schema: "beauty",
                table: "AssistantSessions",
                column: "StartedAtUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AssistantSessions",
                schema: "beauty");

            migrationBuilder.DropIndex(
                name: "IX_Orders_BeautyRecommendationId",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "SessionId",
                schema: "beauty",
                table: "Recommendations");

            migrationBuilder.DropColumn(
                name: "AddedToCartAtUtc",
                schema: "beauty",
                table: "RecommendationItems");

            migrationBuilder.DropColumn(
                name: "BeautyRecommendationId",
                table: "Orders");
        }
    }
}
