using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>A-14: invalid addresses return the exact legacy English messages keyed by field, over HTTP.</summary>
public sealed class CheckoutValidationAddressTests : CustomerTestBase
{
    // Pinned literals from docs/backend/ACCEPTANCE.md section 3 ("Exact English messages preserved").
    private const string FullNameMessage = "Full name must be at least 3 characters";
    private const string MobileMessage = "Please enter a valid 11-digit Egyptian mobile number (e.g., 01012345678)";
    private const string GovernorateMessage = "Please select a governorate";
    private const string CityMessage = "Please enter your city/district";
    private const string StreetMessage = "Please enter a detailed street address";

    public CheckoutValidationAddressTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static JsonObject ValidAddressJson() => new()
    {
        ["fullName"] = "Sarah Ahmed",
        ["mobileNumber"] = "01012345678",
        ["governorate"] = "Cairo",
        ["city"] = "New Cairo",
        ["streetAddress"] = "Street 90, Villa 12"
    };

    private static JsonNode OrderBody(string token, JsonNode? address) => new JsonObject
    {
        ["items"] = new JsonArray(new JsonObject { ["variantId"] = "var-1-2", ["quantity"] = 1 }),
        ["shippingAddress"] = address,
        ["customerEmail"] = "buyer@example.com",
        ["quoteToken"] = token
    };

    public static TheoryData<string, string, string> InvalidFields => new()
    {
        { "fullName", "Ab", FullNameMessage },
        { "fullName", "  ", FullNameMessage },
        { "mobileNumber", "01912345678", MobileMessage },
        { "mobileNumber", "0101234567", MobileMessage },
        { "mobileNumber", "12345678901", MobileMessage },
        { "governorate", "C", GovernorateMessage },
        { "city", "", CityMessage },
        { "streetAddress", "St 9", StreetMessage }
    };

    private static void AssertOnlyField(JsonNode problem, string field, string message)
    {
        Assert.Equal("ValidationFailed", problem["errorCode"]!.GetValue<string>());
        var errors = problem["errors"]!.AsObject();
        Assert.Single(errors);
        Assert.Equal(message, errors[field]![0]!.GetValue<string>());
    }

    [Theory]
    [MemberData(nameof(InvalidFields))]
    public async Task Placing_an_order_with_an_invalid_address_field_reports_the_legacy_message(
        string field, string value, string message)
    {
        await SetStockAsync("var-1-2", 50);
        var (session, _) = await NewLoggedInSessionAsync();
        var token = (await session.QuoteAsync(new[] { ("var-1-2", 1) }))["quoteToken"]!.GetValue<string>();
        var address = ValidAddressJson();
        address[field] = value;

        var stockBefore = await StockOfAsync("var-1-2");
        var ordersBefore = await OrderCountAsync();
        var key = NewIdempotencyKey();

        var response = await session.SendAsync(HttpMethod.Post, "/api/v1/orders", OrderBody(token, address), key);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        AssertOnlyField(await ApiSession.ReadJsonAsync(response), field, message);
        Assert.Equal(stockBefore, await StockOfAsync("var-1-2"));
        Assert.Equal(ordersBefore, await OrderCountAsync());

        // The rejected attempt did not reserve the key: the corrected address goes through with it.
        var corrected = await session.SendAsync(
            HttpMethod.Post, "/api/v1/orders", OrderBody(token, ValidAddressJson()), key);
        Assert.Equal(HttpStatusCode.Created, corrected.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Placing_an_order_with_no_address_reports_every_field(bool omitAddressObject)
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var token = (await session.QuoteAsync(new[] { ("var-1-2", 1) }))["quoteToken"]!.GetValue<string>();

        var response = await session.SendAsync(
            HttpMethod.Post,
            "/api/v1/orders",
            OrderBody(token, omitAddressObject ? null : new JsonObject()),
            NewIdempotencyKey());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("ValidationFailed", problem["errorCode"]!.GetValue<string>());
        var errors = problem["errors"]!.AsObject();
        Assert.Equal(5, errors.Count);
        Assert.Equal(FullNameMessage, errors["fullName"]![0]!.GetValue<string>());
        Assert.Equal(MobileMessage, errors["mobileNumber"]![0]!.GetValue<string>());
        Assert.Equal(GovernorateMessage, errors["governorate"]![0]!.GetValue<string>());
        Assert.Equal(CityMessage, errors["city"]![0]!.GetValue<string>());
        Assert.Equal(StreetMessage, errors["streetAddress"]![0]!.GetValue<string>());
    }

    [Theory]
    [MemberData(nameof(InvalidFields))]
    public async Task Saving_an_invalid_address_to_the_address_book_reports_the_legacy_message(
        string field, string value, string message)
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var address = ValidAddressJson();
        address[field] = value;

        var response = await session.SendAsync(HttpMethod.Post, "/api/v1/customer/addresses", address);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        AssertOnlyField(await ApiSession.ReadJsonAsync(response), field, message);

        var list = await session.Client.GetAsync("/api/v1/customer/addresses");
        Assert.Empty((await ApiSession.ReadJsonAsync(list))["addresses"]!.AsArray());
    }

    [Fact]
    public async Task Saving_an_empty_address_to_the_address_book_reports_every_field()
    {
        var (session, _) = await NewLoggedInSessionAsync();

        var response = await session.SendAsync(HttpMethod.Post, "/api/v1/customer/addresses", new JsonObject());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ApiSession.ReadJsonAsync(response);
        Assert.Equal("ValidationFailed", problem["errorCode"]!.GetValue<string>());
        var errors = problem["errors"]!.AsObject();
        Assert.Equal(5, errors.Count);
        Assert.Equal(FullNameMessage, errors["fullName"]![0]!.GetValue<string>());
        Assert.Equal(MobileMessage, errors["mobileNumber"]![0]!.GetValue<string>());
        Assert.Equal(GovernorateMessage, errors["governorate"]![0]!.GetValue<string>());
        Assert.Equal(CityMessage, errors["city"]![0]!.GetValue<string>());
        Assert.Equal(StreetMessage, errors["streetAddress"]![0]!.GetValue<string>());
    }

    [Theory]
    [InlineData("010 1234 5678")]
    [InlineData("01198765432")]
    public async Task Formatted_but_valid_mobile_numbers_are_accepted(string mobile)
    {
        var (session, _) = await NewLoggedInSessionAsync();
        var address = ValidAddressJson();
        address["mobileNumber"] = mobile;

        var response = await session.SendAsync(HttpMethod.Post, "/api/v1/customer/addresses", address);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var stored = (await ApiSession.ReadJsonAsync(response))["addresses"]![0]!;
        Assert.Equal(
            mobile.Replace(" ", string.Empty),
            stored["mobileNumber"]!.GetValue<string>().Replace(" ", string.Empty));
    }
}
