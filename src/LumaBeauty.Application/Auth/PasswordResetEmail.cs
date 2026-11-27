using System.Net;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Application.Auth;

/// <summary>
/// The password-reset email, in the language the customer was reading the storefront in (Arabic for <c>ar</c>, English
/// for anything else). What comes from outside the code, the customer's name and the link, is encoded for the part of
/// the message it lands in: a name typed at registration must not be able to put markup into the mail.
/// </summary>
public static class PasswordResetEmail
{
    private sealed record Copy(
        bool RightToLeft,
        string Subject,
        Func<string, string> Greeting,
        Func<int, string> Intro,
        string Button,
        string LinkHint,
        string IgnoreNote,
        string Brand);

    private static readonly Copy English = new(
        RightToLeft: false,
        Subject: "Reset your Dr Cosmetics password",
        Greeting: name => name.Length == 0 ? "Hello," : $"Hello {name},",
        Intro: minutes =>
            "We received a request to reset the password of your Dr Cosmetics account. Choose a new password with the "
            + $"button below. The link works for {minutes} minutes and can be used once.",
        Button: "Choose a new password",
        LinkHint: "If the button does not work, copy this address into your browser:",
        IgnoreNote: "If you did not ask for this, you can ignore this email. Your password stays as it is.",
        Brand: "Dr Cosmetics");

    private static readonly Copy Arabic = new(
        RightToLeft: true,
        Subject: "إعادة تعيين كلمة المرور في دكتور كوزمتكس",
        Greeting: name => name.Length == 0 ? "مرحباً،" : $"مرحباً {name}،",
        Intro: minutes =>
            "تلقينا طلباً لإعادة تعيين كلمة المرور الخاصة بحسابك في دكتور كوزمتكس. اختاري كلمة مرور جديدة عبر الزر أدناه. "
            + $"الرابط صالح لمدة {minutes} دقيقة ويمكن استخدامه مرة واحدة فقط.",
        Button: "اختيار كلمة مرور جديدة",
        LinkHint: "إذا لم يعمل الزر، فانسخي هذا الرابط والصقيه في المتصفح:",
        IgnoreNote: "إذا لم تطلبي ذلك، فتجاهلي هذه الرسالة وستبقى كلمة المرور كما هي.",
        Brand: "دكتور كوزمتكس");

    public static EmailMessage Build(string toAddress, string fullName, string link, int validMinutes, string? language)
    {
        var copy = string.Equals(language, "ar", StringComparison.OrdinalIgnoreCase) ? Arabic : English;
        var name = fullName.Trim();
        var greeting = copy.Greeting(name);
        var intro = copy.Intro(validMinutes);

        return new EmailMessage(
            toAddress,
            name,
            copy.Subject,
            Html(copy, greeting, intro, link),
            string.Join("\n\n", greeting, intro, $"{copy.Button}:\n{link}", copy.IgnoreNote, copy.Brand));
    }

    private static string Html(Copy copy, string greeting, string intro, string link)
    {
        var direction = copy.RightToLeft ? "rtl" : "ltr";
        var align = copy.RightToLeft ? "right" : "left";
        var language = copy.RightToLeft ? "ar" : "en";
        var href = WebUtility.HtmlEncode(link);

        return $$"""
            <!doctype html>
            <html lang="{{language}}" dir="{{direction}}">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"></head>
            <body style="margin:0;padding:0;background:#FAF7F5;">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#FAF7F5;">
              <tr><td align="center" style="padding:24px 12px;">
                <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:520px;background:#FFFFFF;border:1px solid #E8D6D1;border-radius:16px;">
                  <tr><td style="padding:28px 28px 4px 28px;text-align:{{align}};font-family:Georgia,'Times New Roman',serif;font-size:22px;font-weight:bold;color:#3B2332;">{{WebUtility.HtmlEncode(copy.Brand)}}</td></tr>
                  <tr><td style="padding:8px 28px 28px 28px;text-align:{{align}};font-family:Tahoma,Arial,sans-serif;font-size:15px;line-height:1.7;color:#2D1E2F;">
                    <p style="margin:12px 0;">{{WebUtility.HtmlEncode(greeting)}}</p>
                    <p style="margin:12px 0;">{{WebUtility.HtmlEncode(intro)}}</p>
                    <p style="margin:24px 0;"><a href="{{href}}" style="display:inline-block;background:#3B2332;color:#FFFFFF;text-decoration:none;padding:12px 22px;border-radius:12px;font-weight:bold;">{{WebUtility.HtmlEncode(copy.Button)}}</a></p>
                    <p style="margin:12px 0;font-size:13px;color:#8B6E7E;">{{WebUtility.HtmlEncode(copy.LinkHint)}}<br><a href="{{href}}" style="color:#8B263E;word-break:break-all;">{{href}}</a></p>
                    <p style="margin:12px 0;font-size:13px;color:#8B6E7E;">{{WebUtility.HtmlEncode(copy.IgnoreNote)}}</p>
                  </td></tr>
                </table>
              </td></tr>
            </table>
            </body>
            </html>
            """;
    }
}
