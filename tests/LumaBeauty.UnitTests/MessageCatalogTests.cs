using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Text.RegularExpressions;
using LumaBeauty.Api.Common;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Localization;

namespace LumaBeauty.UnitTests;

/// <summary>
/// A message that exists in one language only reaches a visitor as the key itself, or as the wrong language, and no
/// compiler or request-time check notices. These tests read the resource files the way the host does and hold every
/// catalog to the same rule: each key has text in English and in Arabic, and the two agree about their placeholders.
/// </summary>
public sealed class MessageCatalogTests
{
    private static readonly Regex Placeholder = new(@"\{\d+\}", RegexOptions.Compiled);
    private static readonly Regex ArabicLetter = new(@"\p{IsArabic}", RegexOptions.Compiled);

    private static Dictionary<string, string> Read(Type catalog, CultureInfo culture)
    {
        var manager = new ResourceManager(catalog.FullName!, catalog.Assembly);

        // tryParents: false, so a key missing from the Arabic file is missing, not quietly answered in English.
        var set = manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No {culture.Name} resources for {catalog.FullName}.");

        return set.Cast<DictionaryEntry>().ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!);
    }

    private static IEnumerable<string> KeysOf(IEnumerable<Type> keyClasses) =>
        keyClasses.SelectMany(type => type
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field is { IsLiteral: true } && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!));

    private static void AssertNone(IEnumerable<string> offenders, string what)
    {
        var list = offenders.ToList();
        Assert.True(list.Count == 0, $"{what}: {string.Join(", ", list)}");
    }

    private static void AssertCompleteInBothLanguages(Type catalog, IReadOnlyCollection<string> expectedKeys)
    {
        var english = Read(catalog, CultureInfo.InvariantCulture);
        var arabic = Read(catalog, CultureInfo.GetCultureInfo("ar"));

        AssertNone(expectedKeys.Where(key => !english.ContainsKey(key)), "keys with no English text");
        AssertNone(expectedKeys.Where(key => !arabic.ContainsKey(key)), "keys with no Arabic text");

        // No text without a key (a renamed or deleted message left behind), and the two files list the same keys.
        AssertNone(english.Keys.Except(expectedKeys), "English texts no code refers to");
        AssertNone(arabic.Keys.Except(english.Keys), "Arabic texts with no English counterpart");

        foreach (var key in expectedKeys)
        {
            Assert.False(string.IsNullOrWhiteSpace(english[key]), $"{key} has no English text.");
            Assert.False(string.IsNullOrWhiteSpace(arabic[key]), $"{key} has no Arabic text.");
            Assert.True(ArabicLetter.IsMatch(arabic[key]), $"{key} has no Arabic letter in its Arabic text: {arabic[key]}");
            Assert.Equal(
                Placeholder.Matches(english[key]).Select(match => match.Value).Order(),
                Placeholder.Matches(arabic[key]).Select(match => match.Value).Order());
        }
    }

    [Fact]
    public void Every_application_message_has_english_and_arabic_text_with_the_same_placeholders()
    {
        var keyClasses = typeof(ApplicationMessages).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: true, IsSealed: true }
                && type.Namespace == typeof(ApplicationMessages).Namespace);

        var keys = KeysOf(keyClasses).ToList();

        Assert.NotEmpty(keys);
        Assert.Equal(keys.Count, keys.Distinct().Count());
        AssertCompleteInBothLanguages(typeof(ApplicationMessages), keys);
    }

    [Fact]
    public void Every_api_message_and_every_error_title_has_english_and_arabic_text()
    {
        var keys = KeysOf([typeof(ErrorMessages)]).ToList();

        // A title is looked up by error code, so its keys are the codes themselves; "LockedOut" is the one code the
        // application raises outside ErrorCodes.
        var codes = typeof(ErrorCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
            .Append("LockedOut")
            .ToHashSet();

        var english = Read(typeof(ApiMessages), CultureInfo.InvariantCulture);
        var titles = english.Keys
            .Where(key => key.StartsWith("Title.", StringComparison.Ordinal) && key != ErrorMessages.DefaultTitle)
            .ToList();

        Assert.All(titles, key => Assert.Contains(key["Title.".Length..], codes));
        AssertCompleteInBothLanguages(typeof(ApiMessages), [.. keys.Where(key => key != ErrorMessages.DefaultTitle), ErrorMessages.DefaultTitle, .. titles]);
    }

    [Theory]
    [InlineData(ErrorCodes.ValidationFailed)]
    [InlineData(ErrorCodes.NotAuthenticated)]
    [InlineData(ErrorCodes.Forbidden)]
    [InlineData(ErrorCodes.NotFound)]
    [InlineData(ErrorCodes.RateLimited)]
    [InlineData(ErrorCodes.CsrfVerificationFailed)]
    [InlineData(ErrorCodes.ConcurrencyConflict)]
    [InlineData(ErrorCodes.InternalError)]
    public void The_codes_the_api_raises_itself_have_a_title_of_their_own_in_both_languages(string code)
    {
        Assert.Contains(ErrorMessages.Title(code), Read(typeof(ApiMessages), CultureInfo.InvariantCulture).Keys);
        Assert.Contains(ErrorMessages.Title(code), Read(typeof(ApiMessages), CultureInfo.GetCultureInfo("ar")).Keys);
    }

    [Fact]
    public void A_catalog_answers_in_the_language_of_the_request_and_in_english_when_asked_for_nothing_else()
    {
        using (TestLocalization.In("ar"))
        {
            Assert.Equal("يرجى تسجيل الدخول للمتابعة.", TestLocalization.Api[ErrorMessages.NotAuthenticated].Value);
        }

        using (TestLocalization.In("en"))
        {
            Assert.Equal("Sign in to continue.", TestLocalization.Api[ErrorMessages.NotAuthenticated].Value);
        }

        // A language the catalogs are not written in falls back to the English text, never to the key.
        using (TestLocalization.In("fr"))
        {
            Assert.Equal("Sign in to continue.", TestLocalization.Api[ErrorMessages.NotAuthenticated].Value);
        }
    }
}
