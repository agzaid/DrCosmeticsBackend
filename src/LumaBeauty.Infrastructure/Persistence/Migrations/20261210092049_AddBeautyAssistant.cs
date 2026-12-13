using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LumaBeauty.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBeautyAssistant : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "beauty");

            migrationBuilder.CreateTable(
                name: "BudgetRanges",
                schema: "beauty",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MinAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    MaxAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    LabelEn = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    LabelAr = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BudgetRanges", x => x.Id);
                    table.CheckConstraint("CK_BudgetRanges_Max", "[MaxAmount] IS NULL OR [MaxAmount] > [MinAmount]");
                    table.CheckConstraint("CK_BudgetRanges_Min", "[MinAmount] >= 0");
                });

            migrationBuilder.CreateTable(
                name: "Concerns",
                schema: "beauty",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Domain = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    NameEn = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    NameAr = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Concerns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Ingredients",
                schema: "beauty",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    NameEn = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    NameAr = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    InciName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    DescriptionEn = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    DescriptionAr = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    PurposeEn = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    PurposeAr = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    KnownRestrictionsEn = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    KnownRestrictionsAr = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    ReferenceSource = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    LastReviewedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    AllergenGroup = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true, collation: "Latin1_General_100_BIN2"),
                    Active = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Ingredients", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Profiles",
                schema: "beauty",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Domain = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    SkinTypeKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    ConcernKeys = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Budget = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    RoutineSize = table.Column<int>(type: "int", nullable: true),
                    SensitiveAnswersProtected = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    ConsentGivenAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Profiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Questions",
                schema: "beauty",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Domain = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Type = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    TitleEn = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    TitleAr = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    HelpEn = table.Column<string>(type: "nvarchar(600)", maxLength: 600, nullable: false),
                    HelpAr = table.Column<string>(type: "nvarchar(600)", maxLength: 600, nullable: false),
                    Required = table.Column<bool>(type: "bit", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false),
                    ConditionQuestionKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true, collation: "Latin1_General_100_BIN2"),
                    ConditionOptionKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true, collation: "Latin1_General_100_BIN2"),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Questions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Recommendations",
                schema: "beauty",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerUserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    GuestSessionId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Domain = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    SkinTypeKey = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    ConcernKeys = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Budget = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    RoutineSize = table.Column<int>(type: "int", nullable: false),
                    Language = table.Column<string>(type: "nvarchar(5)", maxLength: 5, nullable: false),
                    SensitiveAnswersProtected = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    Saved = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Recommendations", x => x.Id);
                    table.CheckConstraint("CK_Recommendations_Budget", "[Budget] >= 0");
                    table.CheckConstraint("CK_Recommendations_Owner", "([OwnerUserId] IS NOT NULL AND [GuestSessionId] IS NULL) OR ([OwnerUserId] IS NULL AND [GuestSessionId] IS NOT NULL)");
                });

            migrationBuilder.CreateTable(
                name: "RoutineSteps",
                schema: "beauty",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Domain = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    NameEn = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    NameAr = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Essential = table.Column<bool>(type: "bit", nullable: false),
                    Morning = table.Column<bool>(type: "bit", nullable: false),
                    Evening = table.Column<bool>(type: "bit", nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoutineSteps", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Settings",
                schema: "beauty",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    EngineEnabled = table.Column<bool>(type: "bit", nullable: false),
                    SkinTypeWeight = table.Column<int>(type: "int", nullable: false),
                    ConcernWeight = table.Column<int>(type: "int", nullable: false),
                    PreferenceWeight = table.Column<int>(type: "int", nullable: false),
                    ValueWeight = table.Column<int>(type: "int", nullable: false),
                    RatingWeight = table.Column<int>(type: "int", nullable: false),
                    MaxProducts = table.Column<int>(type: "int", nullable: false),
                    MinimumSuitabilityPercent = table.Column<int>(type: "int", nullable: false),
                    MinimumMarginalBenefitPercent = table.Column<int>(type: "int", nullable: false),
                    RatingConfidenceReviews = table.Column<int>(type: "int", nullable: false),
                    RecommendationRetentionDays = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Settings", x => x.Id);
                    table.CheckConstraint("CK_BeautySettings_MaxProducts", "[MaxProducts] BETWEEN 1 AND 10");
                    table.CheckConstraint("CK_BeautySettings_Percents", "[MinimumSuitabilityPercent] BETWEEN 0 AND 100 AND [MinimumMarginalBenefitPercent] BETWEEN 0 AND 100");
                    table.CheckConstraint("CK_BeautySettings_Retention", "[RecommendationRetentionDays] BETWEEN 1 AND 365");
                    table.CheckConstraint("CK_BeautySettings_Singleton", "[Id] = 1");
                    table.CheckConstraint("CK_BeautySettings_Weights", "[SkinTypeWeight] >= 0 AND [ConcernWeight] >= 0 AND [PreferenceWeight] >= 0 AND [ValueWeight] >= 0 AND [RatingWeight] >= 0 AND [SkinTypeWeight] + [ConcernWeight] + [PreferenceWeight] + [ValueWeight] + [RatingWeight] = 100");
                });

            migrationBuilder.CreateTable(
                name: "SkinTypes",
                schema: "beauty",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    Domain = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    NameEn = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    NameAr = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SkinTypes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "IngredientCompatibilityRules",
                schema: "beauty",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IngredientAId = table.Column<int>(type: "int", nullable: false),
                    IngredientBId = table.Column<int>(type: "int", nullable: false),
                    Severity = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ReasonEn = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ReasonAr = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ReferenceSource = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    LastReviewedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Active = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_IngredientCompatibilityRules", x => x.Id);
                    table.CheckConstraint("CK_IngredientCompatibilityRules_Order", "[IngredientAId] < [IngredientBId]");
                    table.ForeignKey(
                        name: "FK_IngredientCompatibilityRules_Ingredients_IngredientAId",
                        column: x => x.IngredientAId,
                        principalSchema: "beauty",
                        principalTable: "Ingredients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_IngredientCompatibilityRules_Ingredients_IngredientBId",
                        column: x => x.IngredientBId,
                        principalSchema: "beauty",
                        principalTable: "Ingredients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QuestionOptions",
                schema: "beauty",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    QuestionId = table.Column<int>(type: "int", nullable: false),
                    Key = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false, collation: "Latin1_General_100_BIN2"),
                    LabelEn = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    LabelAr = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    IconName = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    Active = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuestionOptions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuestionOptions_Questions_QuestionId",
                        column: x => x.QuestionId,
                        principalSchema: "beauty",
                        principalTable: "Questions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProductProfiles",
                schema: "beauty",
                columns: table => new
                {
                    ProductId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    RoutineStepId = table.Column<int>(type: "int", nullable: true),
                    UsesMorning = table.Column<bool>(type: "bit", nullable: false),
                    UsesEvening = table.Column<bool>(type: "bit", nullable: false),
                    Origin = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    FragranceFree = table.Column<bool>(type: "bit", nullable: false),
                    Lightweight = table.Column<bool>(type: "bit", nullable: false),
                    NonGreasy = table.Column<bool>(type: "bit", nullable: false),
                    IngredientsReviewed = table.Column<bool>(type: "bit", nullable: false),
                    ReviewedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ReviewedBy = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                    Eligible = table.Column<bool>(type: "bit", nullable: false),
                    ExclusionNotes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductProfiles", x => x.ProductId);
                    table.CheckConstraint("CK_ProductProfiles_EligibleNeedsReview", "[Eligible] = 0 OR ([IngredientsReviewed] = 1 AND [RoutineStepId] IS NOT NULL AND [Origin] IS NOT NULL AND ([UsesMorning] = 1 OR [UsesEvening] = 1))");
                    table.ForeignKey(
                        name: "FK_ProductProfiles_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ProductProfiles_RoutineSteps_RoutineStepId",
                        column: x => x.RoutineStepId,
                        principalSchema: "beauty",
                        principalTable: "RoutineSteps",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RecommendationItems",
                schema: "beauty",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    RecommendationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Option = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    RoutineStepId = table.Column<int>(type: "int", nullable: false),
                    ProductId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    VariantId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    UnitPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Score = table.Column<decimal>(type: "decimal(5,4)", precision: 5, scale: 4, nullable: false),
                    Owned = table.Column<bool>(type: "bit", nullable: false),
                    Optional = table.Column<bool>(type: "bit", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    ReasonKeys = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecommendationItems", x => x.Id);
                    table.CheckConstraint("CK_RecommendationItems_UnitPrice", "[UnitPrice] >= 0");
                    table.ForeignKey(
                        name: "FK_RecommendationItems_Recommendations_RecommendationId",
                        column: x => x.RecommendationId,
                        principalSchema: "beauty",
                        principalTable: "Recommendations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_RecommendationItems_RoutineSteps_RoutineStepId",
                        column: x => x.RoutineStepId,
                        principalSchema: "beauty",
                        principalTable: "RoutineSteps",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProductConcerns",
                schema: "beauty",
                columns: table => new
                {
                    ProductId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ConcernId = table.Column<int>(type: "int", nullable: false),
                    Strength = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductConcerns", x => new { x.ProductId, x.ConcernId });
                    table.CheckConstraint("CK_ProductConcerns_Strength", "[Strength] BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "FK_ProductConcerns_Concerns_ConcernId",
                        column: x => x.ConcernId,
                        principalSchema: "beauty",
                        principalTable: "Concerns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductConcerns_ProductProfiles_ProductId",
                        column: x => x.ProductId,
                        principalSchema: "beauty",
                        principalTable: "ProductProfiles",
                        principalColumn: "ProductId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProductIngredients",
                schema: "beauty",
                columns: table => new
                {
                    ProductId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    IngredientId = table.Column<int>(type: "int", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductIngredients", x => new { x.ProductId, x.IngredientId });
                    table.CheckConstraint("CK_ProductIngredients_Position", "[Position] >= 1");
                    table.ForeignKey(
                        name: "FK_ProductIngredients_Ingredients_IngredientId",
                        column: x => x.IngredientId,
                        principalSchema: "beauty",
                        principalTable: "Ingredients",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductIngredients_ProductProfiles_ProductId",
                        column: x => x.ProductId,
                        principalSchema: "beauty",
                        principalTable: "ProductProfiles",
                        principalColumn: "ProductId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ProductSkinTypes",
                schema: "beauty",
                columns: table => new
                {
                    ProductId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SkinTypeId = table.Column<int>(type: "int", nullable: false),
                    Suitability = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductSkinTypes", x => new { x.ProductId, x.SkinTypeId });
                    table.ForeignKey(
                        name: "FK_ProductSkinTypes_ProductProfiles_ProductId",
                        column: x => x.ProductId,
                        principalSchema: "beauty",
                        principalTable: "ProductProfiles",
                        principalColumn: "ProductId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ProductSkinTypes_SkinTypes_SkinTypeId",
                        column: x => x.SkinTypeId,
                        principalSchema: "beauty",
                        principalTable: "SkinTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BudgetRanges_Active_SortOrder",
                schema: "beauty",
                table: "BudgetRanges",
                columns: new[] { "Active", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_Concerns_Domain_Key",
                schema: "beauty",
                table: "Concerns",
                columns: new[] { "Domain", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IngredientCompatibilityRules_IngredientAId_IngredientBId",
                schema: "beauty",
                table: "IngredientCompatibilityRules",
                columns: new[] { "IngredientAId", "IngredientBId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_IngredientCompatibilityRules_IngredientBId",
                schema: "beauty",
                table: "IngredientCompatibilityRules",
                column: "IngredientBId");

            migrationBuilder.CreateIndex(
                name: "IX_Ingredients_AllergenGroup",
                schema: "beauty",
                table: "Ingredients",
                column: "AllergenGroup");

            migrationBuilder.CreateIndex(
                name: "IX_Ingredients_Key",
                schema: "beauty",
                table: "Ingredients",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProductConcerns_ConcernId",
                schema: "beauty",
                table: "ProductConcerns",
                column: "ConcernId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductIngredients_IngredientId",
                schema: "beauty",
                table: "ProductIngredients",
                column: "IngredientId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductProfiles_Eligible_RoutineStepId",
                schema: "beauty",
                table: "ProductProfiles",
                columns: new[] { "Eligible", "RoutineStepId" });

            migrationBuilder.CreateIndex(
                name: "IX_ProductProfiles_RoutineStepId",
                schema: "beauty",
                table: "ProductProfiles",
                column: "RoutineStepId");

            migrationBuilder.CreateIndex(
                name: "IX_ProductSkinTypes_SkinTypeId",
                schema: "beauty",
                table: "ProductSkinTypes",
                column: "SkinTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_Profiles_UserId_Domain",
                schema: "beauty",
                table: "Profiles",
                columns: new[] { "UserId", "Domain" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QuestionOptions_QuestionId_Key",
                schema: "beauty",
                table: "QuestionOptions",
                columns: new[] { "QuestionId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Questions_Domain_Active_SortOrder",
                schema: "beauty",
                table: "Questions",
                columns: new[] { "Domain", "Active", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_Questions_Domain_Key",
                schema: "beauty",
                table: "Questions",
                columns: new[] { "Domain", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RecommendationItems_ProductId",
                schema: "beauty",
                table: "RecommendationItems",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_RecommendationItems_RecommendationId",
                schema: "beauty",
                table: "RecommendationItems",
                column: "RecommendationId");

            migrationBuilder.CreateIndex(
                name: "IX_RecommendationItems_RoutineStepId",
                schema: "beauty",
                table: "RecommendationItems",
                column: "RoutineStepId");

            migrationBuilder.CreateIndex(
                name: "IX_Recommendations_CreatedAtUtc",
                schema: "beauty",
                table: "Recommendations",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_Recommendations_ExpiresAtUtc",
                schema: "beauty",
                table: "Recommendations",
                column: "ExpiresAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_Recommendations_GuestSessionId",
                schema: "beauty",
                table: "Recommendations",
                column: "GuestSessionId");

            migrationBuilder.CreateIndex(
                name: "IX_Recommendations_OwnerUserId",
                schema: "beauty",
                table: "Recommendations",
                column: "OwnerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_RoutineSteps_Domain_Key",
                schema: "beauty",
                table: "RoutineSteps",
                columns: new[] { "Domain", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SkinTypes_Domain_Key",
                schema: "beauty",
                table: "SkinTypes",
                columns: new[] { "Domain", "Key" },
                unique: true);

            // Reference data the questionnaire and the engine are keyed on. Administrators may rename, reorder or
            // switch these off, and add more; the engine never depends on the display text.
            // The rows go in as SQL whose text is pure ASCII (Arabic is spelled with NCHAR code points): the deployment
            // script is run by plain sqlcmd, which would read a UTF-8 file with Arabic in it in the wrong code page.
            var now = "'2026-12-10T00:00:00'";

            SeedNamed(migrationBuilder, "SkinTypes", now,
                (1, "oily", "Oily", "دهنية", 1, null),
                (2, "dry", "Dry", "جافة", 2, null),
                (3, "combination", "Combination", "مختلطة", 3, null),
                (4, "normal", "Normal", "عادية", 4, null),
                (5, "sensitive", "Sensitive", "حساسة", 5, null));

            SeedNamed(migrationBuilder, "Concerns", now,
                (1, "dryness", "Dryness", "الجفاف", 1, null),
                (2, "excess_oil", "Excess oil", "زيادة الدهون", 2, null),
                (3, "acne_prone", "Acne-prone skin", "البشرة المعرّضة لحب الشباب", 3, null),
                (4, "uneven_tone", "Uneven skin tone", "عدم توحيد لون البشرة", 4, null),
                (5, "dark_spots", "Dark spots", "البقع الداكنة", 5, null),
                (6, "dullness", "Dullness", "بهتان البشرة", 6, null),
                (7, "sensitivity", "Sensitivity", "حساسية البشرة", 7, null),
                (8, "fine_lines", "Fine lines", "الخطوط الدقيقة", 8, null),
                (9, "maintenance", "General skincare maintenance", "العناية العامة بالبشرة", 9, null));

            // Flags are Essential, Morning, Evening.
            SeedNamed(migrationBuilder, "RoutineSteps", now,
                (1, "cleanser", "Cleanser", "غسول", 1, "1, 1, 1"),
                (2, "toner", "Toner", "تونر", 2, "0, 1, 1"),
                (3, "exfoliant", "Exfoliant", "مقشّر", 3, "0, 0, 1"),
                (4, "serum", "Serum", "سيروم", 4, "0, 1, 1"),
                (5, "moisturizer", "Moisturizer", "مرطّب", 5, "1, 1, 1"),
                (6, "sunscreen", "Sunscreen", "واقي شمس", 6, "1, 1, 0"));

            var ranges = new (int Id, string Min, string Max, string En, string Ar)[]
            {
                (1, "0", "300", "Under 300 EGP", "أقل من 300 جنيه"),
                (2, "300", "500", "300-500 EGP", "من 300 إلى 500 جنيه"),
                (3, "500", "1000", "500-1,000 EGP", "من 500 إلى 1,000 جنيه"),
                (4, "1000", "1500", "1,000-1,500 EGP", "من 1,000 إلى 1,500 جنيه"),
                (5, "1500", "2500", "1,500-2,500 EGP", "من 1,500 إلى 2,500 جنيه")
            };
            migrationBuilder.Sql("SET IDENTITY_INSERT [beauty].[BudgetRanges] ON;");
            foreach (var range in ranges)
            {
                migrationBuilder.Sql(
                    "INSERT INTO [beauty].[BudgetRanges] ([Id], [MinAmount], [MaxAmount], [LabelEn], [LabelAr], [SortOrder], [Active]) "
                    + $"VALUES ({range.Id}, {range.Min}, {range.Max}, {Text(range.En)}, {Text(range.Ar)}, {range.Id}, 1);");
            }

            migrationBuilder.Sql("SET IDENTITY_INSERT [beauty].[BudgetRanges] OFF;");

            // The one settings row, with the assistant switched off until products have been reviewed.
            migrationBuilder.InsertData(
                schema: "beauty",
                table: "Settings",
                columns: new[]
                {
                    "Id", "EngineEnabled", "SkinTypeWeight", "ConcernWeight", "PreferenceWeight", "ValueWeight", "RatingWeight",
                    "MaxProducts", "MinimumSuitabilityPercent", "MinimumMarginalBenefitPercent", "RatingConfidenceReviews",
                    "RecommendationRetentionDays", "UpdatedAtUtc", "UpdatedBy"
                },
                values: new object[] { 1, false, 30, 30, 15, 15, 10, 5, 40, 10, 5, 30, new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc), null });
        }

        /// <summary>Inserts rows of a table that has Key, Domain, NameEn/NameAr, SortOrder and audit columns; RoutineSteps also has the three flag bits.</summary>
        private static void SeedNamed(
            MigrationBuilder migrationBuilder,
            string table,
            string now,
            params (int Id, string Key, string En, string Ar, int Sort, string? Flags)[] rows)
        {
            var flagColumns = table == "RoutineSteps" ? "[Essential], [Morning], [Evening], " : string.Empty;
            migrationBuilder.Sql($"SET IDENTITY_INSERT [beauty].[{table}] ON;");
            foreach (var row in rows)
            {
                var flags = row.Flags is null ? string.Empty : row.Flags + ", ";
                migrationBuilder.Sql(
                    $"INSERT INTO [beauty].[{table}] ([Id], [Key], [Domain], [NameEn], [NameAr], {flagColumns}[Active], [SortOrder], [CreatedAtUtc], [UpdatedAtUtc]) "
                    + $"VALUES ({row.Id}, N'{row.Key}', N'Skincare', {Text(row.En)}, {Text(row.Ar)}, {flags}1, {row.Sort}, {now}, {now});");
            }

            migrationBuilder.Sql($"SET IDENTITY_INSERT [beauty].[{table}] OFF;");
        }

        /// <summary>A SQL Unicode string expression written in ASCII only: anything else becomes NCHAR(code point).</summary>
        private static string Text(string value)
        {
            var parts = new List<string>();
            var run = new System.Text.StringBuilder();
            foreach (var character in value)
            {
                if (character < 128)
                {
                    run.Append(character == '\'' ? "''" : character.ToString());
                    continue;
                }

                if (run.Length > 0)
                {
                    parts.Add($"N'{run}'");
                    run.Clear();
                }

                parts.Add($"NCHAR({(int)character})");
            }

            if (run.Length > 0 || parts.Count == 0)
            {
                parts.Add($"N'{run}'");
            }

            return parts.Count == 1 ? parts[0] : "(" + string.Join(" + ", parts) + ")";
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BudgetRanges",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "IngredientCompatibilityRules",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "ProductConcerns",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "ProductIngredients",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "ProductSkinTypes",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "Profiles",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "QuestionOptions",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "RecommendationItems",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "Settings",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "Concerns",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "Ingredients",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "ProductProfiles",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "SkinTypes",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "Questions",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "Recommendations",
                schema: "beauty");

            migrationBuilder.DropTable(
                name: "RoutineSteps",
                schema: "beauty");
        }
    }
}
