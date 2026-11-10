namespace LumaBeauty.Application.Auth;

/// <summary>
/// What the sign-up and password-reset forms accept, defined once. The identity password policy (a minimum length) is
/// the final judge; these checks only turn an obviously unusable value into a field message before any account is touched.
/// </summary>
internal static class AuthInput
{
    public const int MinimumPasswordLength = 8;

    public const string EmailMessage = "Please enter a valid email address";

    public const string PasswordMessage = "Password must be at least 8 characters";

    public static bool IsPlausibleEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && email.Contains('@') && email.Trim().Length >= 5;

    public static bool IsAcceptablePassword(string? password) =>
        !string.IsNullOrWhiteSpace(password) && password.Length >= MinimumPasswordLength;
}
