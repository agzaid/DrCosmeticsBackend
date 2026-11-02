using LumaBeauty.Application.Common;

namespace LumaBeauty.UnitTests;

public sealed class AddressValidationTests
{
    private static AddressInput Valid() => new(
        "Sarah Ahmed", "01012345678", "Cairo", "New Cairo", "Street 90, Villa 12");

    [Fact]
    public void Valid_address_has_no_errors()
    {
        Assert.Empty(AddressValidator.Validate(Valid()));
    }

    // The legacy messages from src/utils/shopLogic.ts ADDRESS_ERROR_MESSAGES, pinned as literals.
    [Fact]
    public void Empty_address_reports_the_original_messages()
    {
        var errors = AddressValidator.Validate(new AddressInput(null, null, null, null, null));

        Assert.Equal(
            new[] { "city", "fullName", "governorate", "mobileNumber", "streetAddress" },
            errors.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "Full name must be at least 3 characters" }, errors["fullName"]);
        Assert.Equal(
            new[] { "Please enter a valid 11-digit Egyptian mobile number (e.g., 01012345678)" },
            errors["mobileNumber"]);
        Assert.Equal(new[] { "Please select a governorate" }, errors["governorate"]);
        Assert.Equal(new[] { "Please enter your city/district" }, errors["city"]);
        Assert.Equal(new[] { "Please enter a detailed street address" }, errors["streetAddress"]);
    }

    [Theory]
    [InlineData("01012345678", true)]
    [InlineData("01198765432", true)]
    [InlineData("01200000000", true)]
    [InlineData("01555555555", true)]
    [InlineData("010 1234 5678", true)]
    [InlineData("01912345678", false)]
    [InlineData("0101234567", false)]
    [InlineData("12345678901", false)]
    public void Egyptian_mobile_rules_match_the_frontend(string phone, bool expected) =>
        Assert.Equal(expected, AddressValidator.IsValidMobile(phone));

    // Boundaries: trimmed length 3 / 2 / 2 / 5 is the shortest accepted; one less is rejected.
    [Theory]
    [InlineData("Abc", "Cairo", "Nasr", "Str 5", false)]
    [InlineData("Ab", "Cairo", "Nasr", "Str 5", true)]
    [InlineData("  Ab  ", "Cairo", "Nasr", "Str 5", true)]
    public void Full_name_needs_three_trimmed_characters(
        string fullName, string governorate, string city, string street, bool rejected)
    {
        var errors = AddressValidator.Validate(new AddressInput(fullName, "01012345678", governorate, city, street));

        Assert.Equal(rejected, errors.ContainsKey("fullName"));
        Assert.Equal(rejected ? 1 : 0, errors.Count);
    }

    [Theory]
    [InlineData("Ca", "Ne", "Str 5", "")]
    [InlineData("C", "Ne", "Str 5", "governorate")]
    [InlineData("Ca", "N", "Str 5", "city")]
    [InlineData("Ca", "Ne", "Str4", "streetAddress")]
    [InlineData("  ", "Ne", "Str 5", "governorate")]
    [InlineData("Ca", "Ne", "      ", "streetAddress")]
    public void Location_fields_have_exact_minimum_lengths_and_exactly_one_error_each(
        string governorate, string city, string street, string expectedFault)
    {
        var errors = AddressValidator.Validate(new AddressInput("Sarah", "01012345678", governorate, city, street));

        Assert.Equal(
            expectedFault.Length == 0 ? Array.Empty<string>() : new[] { expectedFault },
            errors.Keys.ToArray());
    }

    [Fact]
    public void Arabic_values_are_accepted()
    {
        var errors = AddressValidator.Validate(new AddressInput(
            "سارة أحمد", "01012345678", "القاهرة", "القاهرة الجديدة", "شارع 90، فيلا 12"));

        Assert.Empty(errors);
    }
}

