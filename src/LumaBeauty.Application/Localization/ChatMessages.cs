namespace LumaBeauty.Application.Localization;

/// <summary>
/// Keys for what the shopping assistant says to a customer outside the conversation itself: why a message was refused, and
/// what to say when the model had nothing to offer. The text is in both resource files. (What the assistant says inside the
/// conversation is the model's, in the customer's language.)
/// </summary>
public static class ChatMessages
{
    public const string Disabled = "Chat.Error.Disabled";
    public const string SessionRequired = "Chat.Error.SessionRequired";
    public const string Unavailable = "Chat.Error.Unavailable";
    public const string BudgetExhausted = "Chat.Error.BudgetExhausted";
    public const string TooFast = "Chat.Error.TooFast";
    public const string DailyLimit = "Chat.Error.DailyLimit";
    public const string ConversationFull = "Chat.Error.ConversationFull";

    public const string ConsentRequired = "Chat.Validation.ConsentRequired";
    public const string NoticeOutdated = "Chat.Validation.NoticeOutdated";
    public const string InvalidLanguage = "Chat.Validation.InvalidLanguage";
    public const string InvalidSkinType = "Chat.Validation.InvalidSkinType";
    public const string InvalidConcern = "Chat.Validation.InvalidConcern";
    public const string InvalidBudgetRange = "Chat.Validation.InvalidBudgetRange";
    public const string BudgetEither = "Chat.Validation.BudgetEither";

    /// <summary>{0} = the smallest amount, {1} = the largest, in EGP.</summary>
    public const string BudgetAmount = "Chat.Validation.BudgetAmount";

    public const string MessageRequired = "Chat.Validation.MessageRequired";

    /// <summary>{0} = the most characters a message may have.</summary>
    public const string MessageTooLong = "Chat.Validation.MessageTooLong";

    public const string InvalidConversation = "Chat.Validation.InvalidConversation";
    public const string InvalidEvent = "Chat.Validation.InvalidEvent";

    public const string NoAnswer = "Chat.Fallback.NoAnswer";
    public const string NoAnswerWithProducts = "Chat.Fallback.WithProducts";
}
