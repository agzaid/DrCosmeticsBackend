using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>A-28: address-book CRUD is owner-scoped and keeps exactly one default.</summary>
public sealed class CustomerAddressBookTests : CustomerTestBase
{
    public CustomerAddressBookTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static object Address(string label, bool isDefault = false) => new
    {
        label,
        fullName = "Sarah Ahmed",
        mobileNumber = "01012345678",
        governorate = "Cairo",
        city = "New Cairo",
        streetAddress = $"Street 90, {label}",
        buildingApt = "Apt 2B",
        deliveryNotes = "Ring twice",
        isDefault
    };

    private static async Task<JsonArray> AddAsync(ApiSession session, string label, bool isDefault = false)
    {
        var response = await session.SendAsync(
            HttpMethod.Post, "/api/v1/customer/addresses", Address(label, isDefault));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["addresses"]!.AsArray();
    }

    private static async Task<JsonArray> ListAsync(ApiSession session)
    {
        var response = await session.Client.GetAsync("/api/v1/customer/addresses");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiSession.ReadJsonAsync(response))["addresses"]!.AsArray();
    }

    private static JsonNode Labelled(JsonArray addresses, string label) =>
        Assert.Single(addresses, address => address!["label"]!.GetValue<string>() == label)!;

    private static string[] DefaultLabels(JsonArray addresses) =>
        addresses.Where(address => address!["isDefault"]!.GetValue<bool>())
            .Select(address => address!["label"]!.GetValue<string>())
            .ToArray();

    [Fact]
    public async Task Owner_can_create_list_and_delete_their_own_address()
    {
        var (owner, _) = await NewLoggedInSessionAsync();
        Assert.Empty(await ListAsync(owner));

        var afterHome = await AddAsync(owner, "Home");
        var afterWork = await AddAsync(owner, "Work");

        Assert.Single(afterHome);
        Assert.Equal(2, afterWork.Count);
        var listed = await ListAsync(owner);
        Assert.Equal(2, listed.Count);

        var home = Labelled(listed, "Home");
        Assert.StartsWith("addr-", home["id"]!.GetValue<string>());
        Assert.Equal("Sarah Ahmed", home["fullName"]!.GetValue<string>());
        Assert.Equal("01012345678", home["mobileNumber"]!.GetValue<string>());
        Assert.Equal("Cairo", home["governorate"]!.GetValue<string>());
        Assert.Equal("New Cairo", home["city"]!.GetValue<string>());
        Assert.Equal("Street 90, Home", home["streetAddress"]!.GetValue<string>());
        Assert.Equal("Apt 2B", home["buildingApt"]!.GetValue<string>());
        Assert.Equal("Ring twice", home["deliveryNotes"]!.GetValue<string>());

        var workId = Labelled(listed, "Work")["id"]!.GetValue<string>();
        var deleted = await owner.SendAsync(HttpMethod.Delete, $"/api/v1/customer/addresses/{workId}");

        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        var remaining = (await ApiSession.ReadJsonAsync(deleted))["addresses"]!.AsArray();
        Assert.Equal(new[] { "Home" }, remaining.Select(a => a!["label"]!.GetValue<string>()).ToArray());
        Assert.Equal(new[] { "Home" }, (await ListAsync(owner)).Select(a => a!["label"]!.GetValue<string>()).ToArray());

        var again = await owner.SendAsync(HttpMethod.Delete, $"/api/v1/customer/addresses/{workId}");
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task Foreign_delete_returns_404_and_leaves_the_owners_row_intact()
    {
        var (owner, ownerId) = await NewLoggedInSessionAsync();
        var (other, _) = await NewLoggedInSessionAsync();
        var created = await AddAsync(owner, "Home", isDefault: true);
        var addressId = created[0]!["id"]!.GetValue<string>();

        var foreign = await other.SendAsync(HttpMethod.Delete, $"/api/v1/customer/addresses/{addressId}");

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("NotFound", await ErrorCodeOfAsync(foreign));

        var ownerList = await ListAsync(owner);
        var surviving = Assert.Single(ownerList);
        Assert.Equal(addressId, surviving!["id"]!.GetValue<string>());
        Assert.Equal(
            1,
            await ScalarAsync<int>(
                "SELECT COUNT(*) FROM CustomerAddresses WHERE Id = @id AND UserId = @user",
                ("@id", addressId), ("@user", ownerId)));
        Assert.Empty(await ListAsync(other));

        // An unknown id is indistinguishable from someone else's id.
        var unknown = await other.SendAsync(HttpMethod.Delete, "/api/v1/customer/addresses/addr-does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task Users_keep_independent_address_books_with_their_own_defaults()
    {
        var (first, _) = await NewLoggedInSessionAsync();
        var (second, _) = await NewLoggedInSessionAsync();

        await AddAsync(first, "First-home");
        await AddAsync(second, "Second-home");
        await AddAsync(second, "Second-work", isDefault: true);

        var firstList = await ListAsync(first);
        var secondList = await ListAsync(second);

        Assert.Equal(new[] { "First-home" }, firstList.Select(a => a!["label"]!.GetValue<string>()).ToArray());
        Assert.Equal(new[] { "First-home" }, DefaultLabels(firstList)); // second user's default flip did not touch it
        Assert.Equal(new[] { "Second-work" }, DefaultLabels(secondList));
    }

    [Fact]
    public async Task First_address_becomes_default_and_a_later_default_replaces_it()
    {
        var (owner, _) = await NewLoggedInSessionAsync();

        var afterFirst = await AddAsync(owner, "Home", isDefault: false);
        Assert.Equal(new[] { "Home" }, DefaultLabels(afterFirst)); // the first address is always the default

        var afterSecond = await AddAsync(owner, "Work", isDefault: false);
        Assert.Equal(new[] { "Home" }, DefaultLabels(afterSecond)); // a non-default addition leaves it alone

        var afterThird = await AddAsync(owner, "Parents", isDefault: true);
        Assert.Equal(new[] { "Parents" }, DefaultLabels(afterThird)); // exactly one default, the newest
        Assert.Equal(3, afterThird.Count);

        Assert.Equal(new[] { "Parents" }, DefaultLabels(await ListAsync(owner)));
    }

    [Fact]
    public async Task Address_book_requires_a_signed_in_customer()
    {
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.Client.GetAsync("/api/v1/customer/addresses")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await visitor.SendAsync(HttpMethod.Post, "/api/v1/customer/addresses", Address("Home"))).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await visitor.SendAsync(HttpMethod.Delete, "/api/v1/customer/addresses/addr-anything")).StatusCode);
    }
}
