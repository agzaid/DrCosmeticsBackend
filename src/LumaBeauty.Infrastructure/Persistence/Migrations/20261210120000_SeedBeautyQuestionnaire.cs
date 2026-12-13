using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LumaBeauty.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The standard skincare questionnaire. Data only: the model is unchanged, which is why this migration carries no
    /// target-model designer file. The question keys are a contract with the recommendation engine and the wizard
    /// (they read answers by key); an administrator may reword, reorder, condition or switch questions off.
    /// </summary>
    [DbContext(typeof(ApplicationDbContext))]
    [Migration("20261210120000_SeedBeautyQuestionnaire")]
    public partial class SeedBeautyQuestionnaire : Migration
    {
        private sealed record Question(
            int Id, string Key, string Type, string TitleEn, string TitleAr, string HelpEn, string HelpAr,
            bool Required, string ConditionQuestion = null, string ConditionOption = null);

        private sealed record Option(int QuestionId, string Key, string LabelEn, string LabelAr, string Icon);

        private static readonly Question[] Questions =
        {
            new(1, "area", "SingleChoice", "What would you like help with?", "عايزة مساعدة في إيه؟",
                "Pick the area you want a personalised routine for.", "اختاري المجال اللي عايزة روتين مناسب ليه.", true),
            new(2, "skin_type", "SkinType", "What is your skin type?", "نوع بشرتك إيه؟",
                "If you are not sure, choose \"Not sure\" and we will ask two quick questions. This is shopping guidance, not a diagnosis.",
                "لو مش متأكدة اختاري \"مش متأكدة\" وهنسألك سؤالين سريعين. ده إرشاد للتسوق مش تشخيص طبي.", true),
            new(3, "quiz_feel", "SingleChoice", "A few hours after washing your face, how does it feel?", "بعد ما تغسلي وشك بكام ساعة، بتحسي بيه إزاي؟",
                "Answer for a day with no products on your skin.", "جاوبي على أساس يوم من غير ما تحطي أي منتجات.", true, "skin_type", "not_sure"),
            new(4, "quiz_reaction", "SingleChoice", "Does your skin often sting, burn or turn red with new products?", "بشرتك بتلسع أو بتحمرّ مع المنتجات الجديدة؟",
                "These answers only help us suggest a likely skin type.", "الإجابات دي بتساعدنا بس نرجّح نوع بشرتك.", true, "skin_type", "not_sure"),
            new(5, "concerns", "Concerns", "What are your main skincare concerns?", "إيه أهم مشاكل بشرتك؟",
                "Choose all that apply, then mark your top priority.", "اختاري كل اللي ينطبق عليكي، وبعدين حددي أهم أولوية.", true),
            new(6, "owned_steps", "OwnedSteps", "Which products do you already use?", "إيه المنتجات اللي بتستخدميها دلوقتي؟",
                "Mark what you already have. Switch on \"No need to buy again\" for anything you do not want us to recommend.",
                "حددي اللي عندك. فعّلي \"مش محتاجة أشتريه تاني\" لأي منتج مش عايزة نرشحه.", false),
            new(7, "preferences", "MultiChoice", "Any product preferences?", "عندك تفضيلات للمنتجات؟",
                "All optional.", "كلها اختيارية.", false),
            new(8, "preferred_brands", "Brands", "Do you have preferred brands?", "عندك ماركات مفضلة؟",
                "Optional. We will favour them when they suit you.", "اختياري. هنفضّلها لو كانت مناسبة ليكي.", false),
            new(9, "excluded_ingredients", "Ingredients", "Ingredients you would like to avoid", "مكونات عايزة تتجنبيها",
                "Products containing these are never recommended.", "المنتجات اللي فيها المكونات دي مش هنرشحها أبدًا.", false),
            new(10, "allergy_ingredients", "Ingredients", "Known ingredient allergies", "حساسية معروفة من مكونات",
                "Products containing these are never recommended, and products whose ingredients we have not verified are left out when you list an allergy.",
                "المنتجات اللي فيها المكونات دي مش هنرشحها أبدًا، والمنتجات اللي مكوناتها مش متأكدة عندنا بنستبعدها لو سجّلتي حساسية.", false),
            new(11, "budget", "Budget", "What is your total budget for the routine?", "ميزانيتك الإجمالية للروتين كام؟",
                "This is the total for everything we recommend, in Egyptian pounds.", "ده إجمالي كل المنتجات اللي هنرشحها، بالجنيه المصري.", true),
            new(12, "routine_size", "SingleChoice", "How big a routine do you want?", "عايزة روتين كبير قد إيه؟",
                "We never add products just to reach a number.", "مش هنزوّد منتجات بس عشان نوصل لعدد معين.", true)
        };

        private static readonly Option[] Options =
        {
            new(1, "skincare", "Skincare", "العناية بالبشرة", "droplet"),

            new(2, "not_sure", "Not sure", "مش متأكدة", "question-circle"),

            new(3, "tight", "Tight or rough", "مشدودة أو خشنة", "wind"),
            new(3, "comfortable", "Comfortable", "مريحة", "emoji-smile"),
            new(3, "shiny_all", "Shiny all over", "لامعة في الوش كله", "brightness-high"),
            new(3, "shiny_tzone", "Shiny in the forehead and nose only", "لامعة في الجبهة والأنف بس", "layout-split"),

            new(4, "often", "Often", "كتير", "exclamation-triangle"),
            new(4, "sometimes", "Sometimes", "أحيانًا", "dash-circle"),
            new(4, "rarely", "Rarely or never", "نادرًا أو أبدًا", "check-circle"),

            new(6, "none", "None", "مفيش", "x-circle"),

            new(7, "fragrance_free", "Fragrance-free", "من غير عطر", "flower1"),
            new(7, "lightweight", "Lightweight texture", "قوام خفيف", "feather"),
            new(7, "non_greasy", "Non-greasy", "مش دهني", "droplet-half"),
            new(7, "egyptian_brands", "Egyptian brands", "ماركات مصرية", "geo-alt"),
            new(7, "imported_brands", "Imported brands", "ماركات مستوردة", "globe2"),
            new(7, "no_preference", "No preference", "مفيش تفضيل", "hand-thumbs-up"),

            new(12, "essential", "Essential: 2-3 products", "أساسي: من 2 لـ 3 منتجات", "1-circle"),
            new(12, "balanced", "Balanced: 3-4 products", "متوازن: من 3 لـ 4 منتجات", "2-circle"),
            new(12, "advanced", "Advanced: up to 5 products", "متقدم: لحد 5 منتجات", "3-circle")
        };

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Pure-ASCII SQL (Arabic as NCHAR code points): see AddBeautyAssistant for why.
            const string now = "'2026-12-10T00:00:00'";

            migrationBuilder.Sql("SET IDENTITY_INSERT [beauty].[Questions] ON;");
            var sort = 0;
            foreach (var question in Questions)
            {
                sort += 10;
                migrationBuilder.Sql(
                    "INSERT INTO [beauty].[Questions] ([Id], [Key], [Domain], [Type], [TitleEn], [TitleAr], [HelpEn], [HelpAr], "
                    + "[Required], [SortOrder], [Active], [ConditionQuestionKey], [ConditionOptionKey], [CreatedAtUtc], [UpdatedAtUtc]) "
                    + $"VALUES ({question.Id}, N'{question.Key}', N'Skincare', N'{question.Type}', {Text(question.TitleEn)}, {Text(question.TitleAr)}, "
                    + $"{Text(question.HelpEn)}, {Text(question.HelpAr)}, {(question.Required ? 1 : 0)}, {sort}, 1, "
                    + $"{(question.ConditionQuestion is null ? "NULL" : $"N'{question.ConditionQuestion}'")}, "
                    + $"{(question.ConditionOption is null ? "NULL" : $"N'{question.ConditionOption}'")}, {now}, {now});");
            }

            migrationBuilder.Sql("SET IDENTITY_INSERT [beauty].[Questions] OFF;");

            var orderInQuestion = new Dictionary<int, int>();
            foreach (var option in Options)
            {
                orderInQuestion[option.QuestionId] = orderInQuestion.GetValueOrDefault(option.QuestionId) + 10;
                migrationBuilder.Sql(
                    "INSERT INTO [beauty].[QuestionOptions] ([QuestionId], [Key], [LabelEn], [LabelAr], [IconName], [SortOrder], [Active]) "
                    + $"VALUES ({option.QuestionId}, N'{option.Key}', {Text(option.LabelEn)}, {Text(option.LabelAr)}, N'{option.Icon}', "
                    + $"{orderInQuestion[option.QuestionId]}, 1);");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM [beauty].[QuestionOptions] WHERE [QuestionId] BETWEEN 1 AND 12;");
            migrationBuilder.Sql("DELETE FROM [beauty].[Questions] WHERE [Id] BETWEEN 1 AND 12;");
        }

        /// <summary>A SQL Unicode string expression written in ASCII only: anything else becomes NCHAR(code point).</summary>
        private static string Text(string value)
        {
            var parts = new List<string>();
            var run = new StringBuilder();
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
    }
}
