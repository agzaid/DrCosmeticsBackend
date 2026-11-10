using LumaBeauty.Infrastructure.PriceScraping;

namespace LumaBeauty.UnitTests;

public sealed class PriceNumberTests
{
    [Theory]
    [InlineData("82", "82")]
    [InlineData("131.99", "131.99")]
    [InlineData("82.5", "82.5")]
    [InlineData("82.", "82")]
    [InlineData("131.9900", "131.99")]
    [InlineData("1,299.00", "1299.00")]
    [InlineData("1.299,00", "1299.00")]
    [InlineData("1,299,000.50", "1299000.50")]
    [InlineData("1.299.000,5", "1299000.5")]
    [InlineData("1.299.000", "1299000")]
    [InlineData("1,299,000", "1299000")]
    [InlineData("1,299", "1299")]
    [InlineData("12,50", "12.5")]
    [InlineData("12,5", "12.5")]
    [InlineData("12.345", "12.35")]
    [InlineData("12.344", "12.34")]
    [InlineData("10000000", "10000000")]
    [InlineData("0.005", "0.01")]
    public void Reads_an_amount_in_either_separator_convention(string text, string expected)
    {
        Assert.True(PriceNumber.TryParse(text, out var value));
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), value);
    }

    [Theory]
    [InlineData("٢٥٫٥٠", "25.50")]
    [InlineData("١٬٢٩٩٫٠٠", "1299.00")]
    [InlineData("۱۳۱.۹۹", "131.99")]
    [InlineData("82\u00A0.00", "82.00")]
    [InlineData("1\u202F299,00", "1299.00")]
    [InlineData("1 299.00", "1299.00")]
    public void Reads_arabic_digits_and_every_kind_of_space(string text, string expected)
    {
        Assert.True(PriceNumber.TryParse(text, out var value));
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), value);
    }

    [Theory]
    [InlineData("EGP 82.00")]
    [InlineData("EGP82.00")]
    [InlineData("82.00 EGP")]
    [InlineData("82.00EGP")]
    [InlineData("E£82.00")]
    [InlineData("E£ 82.00")]
    [InlineData("ج.م 82.00")]
    [InlineData("82.00 ج.م")]
    [InlineData("L.E. 82.00")]
    [InlineData("LE 82.00")]
    [InlineData("$82.00")]
    [InlineData("Price: 82.00.")]
    public void Ignores_currency_words_and_symbols_around_the_amount(string text)
    {
        Assert.True(PriceNumber.TryParse(text, out var value));
        Assert.Equal(82.00m, value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("EGP")]
    [InlineData("-5")]
    [InlineData("EGP -5.00")]
    [InlineData("82.00-")]
    [InlineData("\u221282")]
    [InlineData("0")]
    [InlineData("0.00")]
    [InlineData("0.004")]
    [InlineData("10000000.01")]
    [InlineData("99999999999999999999999999999999")]
    public void Refuses_text_without_one_positive_amount(string? text)
    {
        Assert.False(PriceNumber.TryParse(text, out var value));
        Assert.Equal(0m, value);
    }

    [Theory]
    [InlineData("From 82.00 to 99.00")]
    [InlineData("EGP 82 EGP 130")]
    [InlineData("82.00 99.00")]
    [InlineData("1e5")]
    [InlineData("82.00 (was 130.00)")]
    [InlineData("82.00/99.00")]
    public void Never_glues_several_numbers_into_one(string text)
    {
        Assert.False(PriceNumber.TryParse(text, out _));
    }

    [Theory]
    [InlineData("1,2,3.00")]
    [InlineData("1,23,456.00")]
    [InlineData("1.2.3,00")]
    [InlineData("1.299,000,00")]
    [InlineData("12.34.56")]
    [InlineData("1.29.000")]
    [InlineData("1,2999")]
    [InlineData("12,345.67,8")]
    [InlineData("82,000,00")]
    [InlineData("82..5")]
    [InlineData("131.99123")]
    [InlineData("131,99123")]
    [InlineData(".50")]
    [InlineData("EGP .50")]
    public void Refuses_malformed_separators_and_more_than_four_decimals(string text)
    {
        Assert.False(PriceNumber.TryParse(text, out _));
    }

    [Fact]
    public void A_dot_with_three_digits_after_it_is_a_decimal_mark_but_a_comma_is_thousands()
    {
        Assert.True(PriceNumber.TryParse("1.299", out var dot));
        Assert.Equal(1.30m, dot);

        Assert.True(PriceNumber.TryParse("1,299", out var comma));
        Assert.Equal(1299m, comma);
    }

    [Theory]
    [InlineData("EGP82.00", "EGP")]
    [InlineData("EGP 82.00", "EGP")]
    [InlineData("82.00 EGP", "EGP")]
    [InlineData("82.00EGP", "EGP")]
    [InlineData("egp 82", "EGP")]
    [InlineData("usd 5.99", "USD")]
    [InlineData("5.99 Usd", "USD")]
    [InlineData("INR 1,299", "INR")]
    [InlineData("E£ 82", "EGP")]
    [InlineData("E£82", "EGP")]
    [InlineData("82 £E", "EGP")]
    [InlineData("82 LE", "EGP")]
    [InlineData("L.E 82", "EGP")]
    [InlineData("L.E. 82", "EGP")]
    [InlineData("82 L.E.", "EGP")]
    [InlineData("ج.م 82", "EGP")]
    [InlineData("82 ج.م", "EGP")]
    [InlineData("٨٢ جنيه", "EGP")]
    [InlineData("€ 12.50", "EUR")]
    [InlineData("12.50€", "EUR")]
    [InlineData("Now only SAR 49 today", "SAR")]
    [InlineData("EGP", "EGP")]
    [InlineData("E£", "EGP")]
    public void Finds_the_currency_written_beside_an_amount(string text, string expected)
    {
        Assert.Equal(expected, PriceNumber.CurrencyIn(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("82.00")]
    [InlineData("$82.00")]
    [InlineData("£82.00")]
    [InlineData("¥ 5000")]
    [InlineData("THEGP 82")]
    [InlineData("82 EGPS")]
    [InlineData("82 LEGO")]
    [InlineData("SALE 82")]
    [InlineData("ABC 82")]
    [InlineData("Price in EGP: 82")]
    public void States_no_currency_when_none_is_clearly_written(string? text)
    {
        Assert.Null(PriceNumber.CurrencyIn(text));
    }
}
