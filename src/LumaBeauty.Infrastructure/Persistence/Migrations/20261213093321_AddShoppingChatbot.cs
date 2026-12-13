using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LumaBeauty.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Adds the shopping assistant's own schema, <c>chat</c>: sessions (the three answers as canonical codes, consent, counters),
    /// the products it recommended, what visitors did with them, the day's usage, and the administrator's settings.
    /// <para>
    /// <b>This migration is additive on purpose.</b> It replaces the questionnaire assistant, whose code and EF mapping are gone
    /// from the model, but it does NOT drop, rename or alter any of that assistant's tables (schema <c>beauty</c>) or the
    /// nullable <c>Orders.BeautyRecommendationId</c> column and its index. EF scaffolds those removals (and even a move of
    /// <c>beauty.Settings</c> and <c>beauty.Recommendations</c> into <c>chat</c>, because the table names coincide) when the
    /// entities leave the model; every one of those operations was deleted by hand, because they would destroy customer data
    /// (saved profiles, generated routines with their encrypted answers, order attribution) without a backup or review.
    /// Leaving them in place also means the previous application version still runs against this schema, so a release can be
    /// rolled back.
    /// </para>
    /// <para>
    /// The retirement of the legacy tables is a separate, deliberate operation: <c>db/retire-beauty-assistant.sql</c>
    /// (see DECISIONS.md, D-CHAT-1). Until it is run the tables are unused and unmapped; the one foreign key that crosses
    /// the schemas, <c>beauty.ProductProfiles → dbo.Products (ON DELETE CASCADE)</c>, keeps behaving as it always did.
    /// </para>
    /// </summary>
    public partial class AddShoppingChatbot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "chat");

            migrationBuilder.CreateTable(
                name: "Sessions",
                schema: "chat",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SecretHash = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ConsentedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    NoticeVersion = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Language = table.Column<string>(type: "varchar(2)", unicode: false, maxLength: 2, nullable: false, collation: "Latin1_General_100_BIN2"),
                    SkinType = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true, collation: "Latin1_General_100_BIN2"),
                    Concern = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true, collation: "Latin1_General_100_BIN2"),
                    BudgetBand = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true, collation: "Latin1_General_100_BIN2"),
                    BudgetMaxEgp = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    MessageCount = table.Column<int>(type: "int", nullable: false),
                    TokensUsed = table.Column<long>(type: "bigint", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ConversationMessageCount = table.Column<int>(type: "int", nullable: false),
                    DayWindowStartUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DayMessageCount = table.Column<int>(type: "int", nullable: false),
                    DayTokenCount = table.Column<long>(type: "bigint", nullable: false),
                    LastMessageAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Sessions", x => x.Id);
                    table.CheckConstraint("CK_Sessions_BudgetBand", "[BudgetBand] IS NULL OR [BudgetBand] IN ('under_200', '200_400', '400_700', '700_1000', 'over_1000')");
                    table.CheckConstraint("CK_Sessions_BudgetMax", "[BudgetMaxEgp] IS NULL OR [BudgetMaxEgp] > 0");
                    table.CheckConstraint("CK_Sessions_Concern", "[Concern] IS NULL OR [Concern] IN ('acne', 'dryness', 'dark_spots', 'sensitivity', 'fine_lines', 'general')");
                    table.CheckConstraint("CK_Sessions_Counters", "[MessageCount] >= 0 AND [TokensUsed] >= 0 AND [ConversationMessageCount] >= 0 AND [DayMessageCount] >= 0 AND [DayTokenCount] >= 0");
                    table.CheckConstraint("CK_Sessions_Language", "[Language] IN ('en', 'ar')");
                    table.CheckConstraint("CK_Sessions_SkinType", "[SkinType] IS NULL OR [SkinType] IN ('oily', 'dry', 'combination', 'sensitive', 'normal', 'not_sure')");
                });

            migrationBuilder.CreateTable(
                name: "UsageDaily",
                schema: "chat",
                columns: table => new
                {
                    Date = table.Column<DateTime>(type: "date", nullable: false),
                    Requests = table.Column<int>(type: "int", nullable: false),
                    FailedRequests = table.Column<int>(type: "int", nullable: false),
                    InputTokens = table.Column<long>(type: "bigint", nullable: false),
                    OutputTokens = table.Column<long>(type: "bigint", nullable: false),
                    EstimatedCostUsd = table.Column<decimal>(type: "decimal(18,6)", precision: 18, scale: 6, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UsageDaily", x => x.Date);
                    table.CheckConstraint("CK_UsageDaily_Counters", "[Requests] >= 0 AND [FailedRequests] >= 0 AND [InputTokens] >= 0 AND [OutputTokens] >= 0 AND [EstimatedCostUsd] >= 0");
                });

            migrationBuilder.CreateTable(
                name: "Settings",
                schema: "chat",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Enabled = table.Column<bool>(type: "bit", nullable: false),
                    Provider = table.Column<string>(type: "varchar(40)", unicode: false, maxLength: 40, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Model = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: false, collation: "Latin1_General_100_BIN2"),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Settings", x => x.Id);
                    table.CheckConstraint("CK_ChatSettings_Singleton", "[Id] = 1");
                });

            migrationBuilder.CreateTable(
                name: "Recommendations",
                schema: "chat",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Recommendations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Recommendations_Sessions_SessionId",
                        column: x => x.SessionId,
                        principalSchema: "chat",
                        principalTable: "Sessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Events",
                schema: "chat",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventType = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false, collation: "Latin1_General_100_BIN2"),
                    ProductId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Events", x => x.Id);
                    table.CheckConstraint("CK_Events_EventType", "[EventType] IN ('product_click', 'add_to_cart')");
                    table.ForeignKey(
                        name: "FK_Events_Sessions_SessionId",
                        column: x => x.SessionId,
                        principalSchema: "chat",
                        principalTable: "Sessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Recommendations_CreatedAtUtc_ProductId",
                schema: "chat",
                table: "Recommendations",
                columns: new[] { "CreatedAtUtc", "ProductId" });

            migrationBuilder.CreateIndex(
                name: "IX_Recommendations_SessionId_ProductId",
                schema: "chat",
                table: "Recommendations",
                columns: new[] { "SessionId", "ProductId" });

            migrationBuilder.CreateIndex(
                name: "IX_Events_CreatedAtUtc_EventType_ProductId",
                schema: "chat",
                table: "Events",
                columns: new[] { "CreatedAtUtc", "EventType", "ProductId" });

            migrationBuilder.CreateIndex(
                name: "IX_Events_SessionId",
                schema: "chat",
                table: "Events",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_CreatedAtUtc",
                schema: "chat",
                table: "Sessions",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_Sessions_SecretHash",
                schema: "chat",
                table: "Sessions",
                column: "SecretHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Reverses exactly what Up added: the chat schema and nothing else. The legacy beauty tables were never touched.
            migrationBuilder.DropTable(
                name: "Events",
                schema: "chat");

            migrationBuilder.DropTable(
                name: "Recommendations",
                schema: "chat");

            migrationBuilder.DropTable(
                name: "Settings",
                schema: "chat");

            migrationBuilder.DropTable(
                name: "UsageDaily",
                schema: "chat");

            migrationBuilder.DropTable(
                name: "Sessions",
                schema: "chat");

            migrationBuilder.Sql("DROP SCHEMA [chat];");
        }
    }
}
