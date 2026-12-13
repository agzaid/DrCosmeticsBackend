using LumaBeauty.Domain.Chat;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace LumaBeauty.Infrastructure.Persistence;

public sealed partial class ApplicationDbContext
{
    /// <summary>Everything the shopping assistant owns. Products, brands, categories and prices stay in <c>dbo</c>.</summary>
    public const string ChatSchema = "chat";

    public DbSet<ChatSession> ChatSessions => Set<ChatSession>();
    public DbSet<ChatRecommendation> ChatRecommendations => Set<ChatRecommendation>();
    public DbSet<ChatEvent> ChatEvents => Set<ChatEvent>();
    public DbSet<ChatUsageDay> ChatUsageDays => Set<ChatUsageDay>();
    public DbSet<ChatbotSettings> ChatbotSettings => Set<ChatbotSettings>();

    // An answer is stored as its canonical code (see ChatCodes), never as the enum's number or a label. A converter is
    // declared for the non-nullable type and EF applies it to the nullable column, passing null through untouched.
    private static readonly ValueConverter<ChatSkinType, string> SkinTypeCodes = new(
        value => value.ToCode(),
        code => ChatCodes.ParseSkinType(code));

    private static readonly ValueConverter<ChatConcern, string> ConcernCodes = new(
        value => value.ToCode(),
        code => ChatCodes.ParseConcern(code));

    private static readonly ValueConverter<ChatBudgetBand, string> BudgetBandCodes = new(
        value => value.ToCode(),
        code => ChatCodes.ParseBudgetBand(code));

    private static readonly ValueConverter<ChatEventType, string> EventTypeCodes = new(
        value => value.ToCode(),
        code => ChatCodes.ParseEventType(code));

    private static void ConfigureChat(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ChatSession>(entity =>
        {
            entity.ToTable("Sessions", ChatSchema, table =>
            {
                // The table can hold nothing but the canonical codes, whatever wrote to it.
                table.HasCheckConstraint(
                    "CK_Sessions_SkinType",
                    $"[SkinType] IS NULL OR [SkinType] IN ({ChatCodes.SqlList(ChatCodes.SkinTypes.Select(value => value.ToCode()))})");
                table.HasCheckConstraint(
                    "CK_Sessions_Concern",
                    $"[Concern] IS NULL OR [Concern] IN ({ChatCodes.SqlList(ChatCodes.Concerns.Select(value => value.ToCode()))})");
                table.HasCheckConstraint(
                    "CK_Sessions_BudgetBand",
                    $"[BudgetBand] IS NULL OR [BudgetBand] IN ({ChatCodes.SqlList(ChatCodes.BudgetBands.Select(value => value.ToCode()))})");
                table.HasCheckConstraint("CK_Sessions_Language", "[Language] IN ('en', 'ar')");
                table.HasCheckConstraint("CK_Sessions_BudgetMax", "[BudgetMaxEgp] IS NULL OR [BudgetMaxEgp] > 0");
                table.HasCheckConstraint(
                    "CK_Sessions_Counters",
                    "[MessageCount] >= 0 AND [TokensUsed] >= 0 AND [ConversationMessageCount] >= 0 "
                    + "AND [DayMessageCount] >= 0 AND [DayTokenCount] >= 0");
            });

            entity.HasKey(session => session.Id);
            entity.Property(session => session.Id).ValueGeneratedNever();
            entity.Property(session => session.SecretHash)
                .HasMaxLength(64)
                .IsFixedLength()
                .IsUnicode(false)
                .UseCollation(MachineKeyCollation)
                .IsRequired();
            entity.Property(session => session.NoticeVersion)
                .HasMaxLength(16)
                .IsUnicode(false)
                .UseCollation(MachineKeyCollation)
                .IsRequired();
            entity.Property(session => session.Language)
                .HasMaxLength(2)
                .IsUnicode(false)
                .UseCollation(MachineKeyCollation)
                .IsRequired();

            entity.Property(session => session.SkinType)
                .HasConversion(SkinTypeCodes).HasMaxLength(16).IsUnicode(false).UseCollation(MachineKeyCollation);
            entity.Property(session => session.Concern)
                .HasConversion(ConcernCodes).HasMaxLength(16).IsUnicode(false).UseCollation(MachineKeyCollation);
            entity.Property(session => session.BudgetBand)
                .HasConversion(BudgetBandCodes).HasMaxLength(16).IsUnicode(false).UseCollation(MachineKeyCollation);
            entity.Property(session => session.BudgetMaxEgp).HasPrecision(18, 2);
            entity.Property(session => session.RowVersion).IsRowVersion();

            // A cookie is turned into its session by this hash.
            entity.HasIndex(session => session.SecretHash).IsUnique();

            // The analytics window and the retention purge both read by creation time.
            entity.HasIndex(session => session.CreatedAtUtc);
        });

        modelBuilder.Entity<ChatRecommendation>(entity =>
        {
            entity.ToTable("Recommendations", ChatSchema);
            entity.HasKey(recommendation => recommendation.Id);
            entity.Property(recommendation => recommendation.ProductId).HasMaxLength(64).IsRequired();

            entity.HasOne<ChatSession>()
                .WithMany(session => session.Recommendations)
                .HasForeignKey(recommendation => recommendation.SessionId)
                .OnDelete(DeleteBehavior.Cascade);

            // "Was this product recommended in this session?" is asked for every click and every add to the bag.
            entity.HasIndex(recommendation => new { recommendation.SessionId, recommendation.ProductId });

            // The analytics' most recommended products, within a window.
            entity.HasIndex(recommendation => new { recommendation.CreatedAtUtc, recommendation.ProductId });
        });

        modelBuilder.Entity<ChatEvent>(entity =>
        {
            entity.ToTable("Events", ChatSchema, table =>
                table.HasCheckConstraint(
                    "CK_Events_EventType",
                    $"[EventType] IN ({ChatCodes.SqlList(ChatCodes.EventTypes.Select(value => value.ToCode()))})"));

            entity.HasKey(chatEvent => chatEvent.Id);
            entity.Property(chatEvent => chatEvent.Type)
                .HasColumnName("EventType")
                .HasConversion(EventTypeCodes)
                .HasMaxLength(16)
                .IsUnicode(false)
                .UseCollation(MachineKeyCollation);
            entity.Property(chatEvent => chatEvent.ProductId).HasMaxLength(64).IsRequired();

            entity.HasOne<ChatSession>()
                .WithMany(session => session.Events)
                .HasForeignKey(chatEvent => chatEvent.SessionId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(chatEvent => chatEvent.SessionId);
            entity.HasIndex(chatEvent => new { chatEvent.CreatedAtUtc, chatEvent.Type, chatEvent.ProductId });
        });

        modelBuilder.Entity<ChatUsageDay>(entity =>
        {
            entity.ToTable("UsageDaily", ChatSchema, table =>
                table.HasCheckConstraint(
                    "CK_UsageDaily_Counters",
                    "[Requests] >= 0 AND [FailedRequests] >= 0 AND [InputTokens] >= 0 AND [OutputTokens] >= 0 AND [EstimatedCostUsd] >= 0"));

            entity.HasKey(usage => usage.Date);
            entity.Property(usage => usage.Date).HasColumnType("date").ValueGeneratedNever();
            entity.Property(usage => usage.EstimatedCostUsd).HasPrecision(18, 6);
        });

        modelBuilder.Entity<ChatbotSettings>(entity =>
        {
            entity.ToTable("Settings", ChatSchema, table =>
                table.HasCheckConstraint("CK_ChatSettings_Singleton", "[Id] = 1"));

            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.Id).ValueGeneratedNever();
            entity.Property(settings => settings.Provider)
                .HasMaxLength(40)
                .IsUnicode(false)
                .UseCollation(MachineKeyCollation)
                .IsRequired();
            entity.Property(settings => settings.Model)
                .HasMaxLength(100)
                .IsUnicode(false)
                .UseCollation(MachineKeyCollation)
                .IsRequired();
            entity.Property(settings => settings.UpdatedBy).HasMaxLength(450);
        });
    }
}
