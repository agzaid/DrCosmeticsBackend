using System.Net;
using System.Text.Json.Nodes;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The COD watchlist: flagging an order by phone/account, manual entries, in-panel alerts on matching new orders,
/// and unread/read state. No email is sent for these alerts.
/// </summary>
public sealed class CodWatchlistTests : AdminTestBase
{
    private const string Root = "/api/v1/admin/watchlist";

    public CodWatchlistTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    private static string Mobile(string prefix = "010") =>
        prefix + Random.Shared.Next(10_000_000, 99_999_999);

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"expected {expected}, got {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private async Task<(string OrderId, string OrderNumber)> PlaceCustomOrderAsync(
        ApiSession buyer, string variantId, string phone, string fullName, string? email = null)
    {
        var items = new[] { (variantId, 1) };
        var quote = await buyer.QuoteAsync(items);
        await buyer.RefreshCsrfAsync();

        var response = await buyer.SendAsync(
            HttpMethod.Post,
            "/api/v1/orders",
            new
            {
                items = new[] { new { variantId, quantity = 1 } },
                shippingAddress = new
                {
                    fullName,
                    mobileNumber = phone,
                    governorate = "Cairo",
                    city = "Nasr City",
                    streetAddress = "12 El-Nasr Street, Apt 4"
                },
                discountCode = (string?)null,
                customerEmail = email,
                quoteToken = quote["quoteToken"]!.GetValue<string>()
            },
            NewIdempotencyKey());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = (await ApiSession.ReadJsonAsync(response))["order"]!;
        return (order["id"]!.GetValue<string>(), order["orderNumber"]!.GetValue<string>());
    }

    private static async Task<JsonNode> FlagOrderAsync(
        ApiSession admin, string orderId, string reason = "FakeOrder", string? note = null)
    {
        await admin.RefreshCsrfAsync();
        var response = await admin.SendAsync(
            HttpMethod.Post, Root, new { sourceOrderId = orderId, reason, note });
        return (await JsonAsync(response, HttpStatusCode.OK))["entry"]!;
    }

    private static string Spaced(string phone) => $"{phone[..3]} {phone[3..7]} {phone[7..]}";

    [Fact]
    public async Task A_flagged_order_raises_one_alert_when_the_same_phone_orders_again_and_can_be_marked_read()
    {
        var admin = await NewAdminAsync();
        var variant = await NewVariantAsync(price: 100m, stock: 20);
        var phone = Mobile("010");

        var (buyer, _) = await NewLoggedInSessionAsync();
        var first = await PlaceCustomOrderAsync(buyer, variant, phone, "Bad Buyer", "bad@example.com");
        var entry = await FlagOrderAsync(admin, first.OrderId, "RefusedDelivery", "Refused the courier");

        Assert.Equal(phone, entry["phone"]!.GetValue<string>());
        Assert.Equal("RefusedDelivery", entry["reason"]!.GetValue<string>());
        Assert.Equal("Refused the courier", entry["note"]!.GetValue<string>());
        Assert.Equal(first.OrderNumber, entry["sourceOrderNumber"]!.GetValue<string>());
        Assert.Equal("Bad Buyer", entry["customerName"]!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(entry["customerId"]!.GetValue<string>()));

        // A guest whose phone is written with spaces is still the same normalized number.
        var guest = NewSession();
        await guest.CreateGuestSessionAsync();
        var second = await PlaceCustomOrderAsync(guest, variant, Spaced(phone), "Guest Buyer");

        var alerts = await JsonAsync(
            await admin.Client.GetAsync($"{Root}/alerts?unreadOnly=true&limit=20"), HttpStatusCode.OK);
        Assert.Equal(1, alerts["unread"]!.GetValue<int>());
        var alert = Assert.Single(alerts["alerts"]!.AsArray())!;
        Assert.Equal(second.OrderNumber, alert["orderNumber"]!.GetValue<string>());
        Assert.Equal(second.OrderId, alert["orderId"]!.GetValue<string>());
        Assert.Equal("phone", alert["matchedBy"]!.GetValue<string>());
        Assert.Equal("RefusedDelivery", alert["reason"]!.GetValue<string>());
        Assert.Null(alert["readAtUtc"]);
        Assert.Null(alert["readBy"]);

        var list = await JsonAsync(
            await admin.Client.GetAsync($"{Root}?search={Uri.EscapeDataString(phone)}&page=1&pageSize=10"),
            HttpStatusCode.OK);
        Assert.Equal(1, list["total"]!.GetValue<int>());
        Assert.Equal(entry["id"]!.GetValue<string>(), list["entries"]![0]!["id"]!.GetValue<string>());

        var marked = await JsonAsync(
            await admin.SendAsync(HttpMethod.Post, $"{Root}/alerts/{alert["id"]!.GetValue<long>()}/read"),
            HttpStatusCode.OK);
        Assert.NotNull(marked["alert"]!["readAtUtc"]!);
        Assert.False(string.IsNullOrWhiteSpace(marked["alert"]!["readBy"]!.GetValue<string>()));

        var afterRead = await JsonAsync(
            await admin.Client.GetAsync($"{Root}/alerts?unreadOnly=true&limit=20"), HttpStatusCode.OK);
        Assert.Equal(0, afterRead["unread"]!.GetValue<int>());
        Assert.Empty(afterRead["alerts"]!.AsArray());
    }

    [Fact]
    public async Task An_account_flag_alerts_on_new_orders_even_with_another_phone_and_read_all_clears_them()
    {
        var admin = await NewAdminAsync();
        var variant = await NewVariantAsync(price: 100m, stock: 20);

        var (buyer, customerId) = await NewLoggedInSessionAsync();
        var first = await PlaceCustomOrderAsync(buyer, variant, Mobile("011"), "Account Buyer", "acct@example.com");
        var entry = await FlagOrderAsync(admin, first.OrderId, "NotReceived");
        Assert.Equal(customerId, entry["customerId"]!.GetValue<string>());
        Assert.Null(entry["note"]);

        // Same account, different phone numbers: only the account identifier can match.
        var second = await PlaceCustomOrderAsync(buyer, variant, Mobile("012"), "Account Buyer", "acct@example.com");
        var third = await PlaceCustomOrderAsync(buyer, variant, Mobile("015"), "Account Buyer", "acct@example.com");

        var alerts = await JsonAsync(
            await admin.Client.GetAsync($"{Root}/alerts?unreadOnly=true&limit=20"), HttpStatusCode.OK);
        Assert.Equal(2, alerts["unread"]!.GetValue<int>());
        var rows = alerts["alerts"]!.AsArray();
        Assert.Equal(
            new[] { second.OrderNumber, third.OrderNumber }.OrderBy(number => number),
            rows.Select(row => row!["orderNumber"]!.GetValue<string>()).OrderBy(number => number));
        Assert.All(rows, row =>
        {
            Assert.Equal("account", row!["matchedBy"]!.GetValue<string>());
            Assert.Equal(customerId, row["customerId"]!.GetValue<string>());
            Assert.Equal("NotReceived", row["reason"]!.GetValue<string>());
        });

        var marked = await JsonAsync(
            await admin.SendAsync(HttpMethod.Post, $"{Root}/alerts/read-all"), HttpStatusCode.OK);
        Assert.Equal(2, marked["marked"]!.GetValue<int>());

        var after = await JsonAsync(
            await admin.Client.GetAsync($"{Root}/alerts?unreadOnly=true&limit=20"), HttpStatusCode.OK);
        Assert.Equal(0, after["unread"]!.GetValue<int>());
        Assert.Empty(after["alerts"]!.AsArray());

        var all = await JsonAsync(
            await admin.Client.GetAsync($"{Root}/alerts?unreadOnly=false&limit=20"), HttpStatusCode.OK);
        Assert.Equal(2, all["alerts"]!.AsArray().Count);
        Assert.All(all["alerts"]!.AsArray(), row => Assert.NotNull(row!["readAtUtc"]!));
    }

    [Fact]
    public async Task Manual_entries_accept_a_phone_or_an_account_email_update_in_place_and_delete()
    {
        var admin = await NewAdminAsync();
        var phone = Mobile("010");

        await admin.RefreshCsrfAsync();
        var first = await JsonAsync(
            await admin.SendAsync(
                HttpMethod.Post, Root, new { phone = $"+20 {phone[1..]}", reason = "FakeOrder", note = "First note" }),
            HttpStatusCode.OK);
        var id = first["entry"]!["id"]!.GetValue<string>();
        Assert.Equal($"+20 {phone[1..]}", first["entry"]!["phone"]!.GetValue<string>());
        Assert.Equal("FakeOrder", first["entry"]!["reason"]!.GetValue<string>());
        Assert.Null(first["entry"]!["customerId"]);

        await admin.RefreshCsrfAsync();
        var updated = await JsonAsync(
            await admin.SendAsync(
                HttpMethod.Post, Root, new { phone, reason = "RefusedDelivery", note = "Updated note" }),
            HttpStatusCode.OK);
        Assert.Equal(id, updated["entry"]!["id"]!.GetValue<string>());
        Assert.Equal("RefusedDelivery", updated["entry"]!["reason"]!.GetValue<string>());
        Assert.Equal("Updated note", updated["entry"]!["note"]!.GetValue<string>());

        // A manual entry can name an existing customer account by email; its id is attached for account matching.
        var (customerId, email, _) = await CreateUserAsync($"watch-{Guid.NewGuid():N}@example.com");
        await admin.RefreshCsrfAsync();
        var byEmail = await JsonAsync(
            await admin.SendAsync(
                HttpMethod.Post, Root, new { email = email.ToUpperInvariant(), reason = "Other", note = "Bad account" }),
            HttpStatusCode.OK);
        Assert.Equal(customerId, byEmail["entry"]!["customerId"]!.GetValue<string>());
        Assert.Equal(email, byEmail["entry"]!["customerEmail"]!.GetValue<string>());

        await admin.RefreshCsrfAsync();
        var removed = await admin.SendAsync(HttpMethod.Delete, $"{Root}/{id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        var gone = await JsonAsync(
            await admin.Client.GetAsync($"{Root}?search={phone}&page=1&pageSize=10"), HttpStatusCode.OK);
        Assert.Equal(0, gone["total"]!.GetValue<int>());

        // Input that cannot identify anything is refused with the field name.
        await admin.RefreshCsrfAsync();
        var badPhone = await JsonAsync(
            await admin.SendAsync(HttpMethod.Post, Root, new { phone = "12345", reason = "FakeOrder" }),
            HttpStatusCode.BadRequest);
        Assert.Contains("phone", badPhone["errors"]!.AsObject().Select(pair => pair.Key));

        await admin.RefreshCsrfAsync();
        var unknownEmail = await JsonAsync(
            await admin.SendAsync(
                HttpMethod.Post, Root, new { email = $"missing-{Guid.NewGuid():N}@example.com", reason = "Other" }),
            HttpStatusCode.BadRequest);
        Assert.Contains("email", unknownEmail["errors"]!.AsObject().Select(pair => pair.Key));

        await admin.RefreshCsrfAsync();
        var noIdentifier = await JsonAsync(
            await admin.SendAsync(HttpMethod.Post, Root, new { reason = "Other" }),
            HttpStatusCode.BadRequest);
        Assert.Contains("identifier", noIdentifier["errors"]!.AsObject().Select(pair => pair.Key));
    }

    [Fact]
    public async Task Only_an_administrator_can_read_or_change_the_watchlist()
    {
        var (customer, _) = await NewLoggedInSessionAsync();
        await customer.RefreshCsrfAsync();
        var visitor = NewSession();
        await visitor.RefreshCsrfAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.Client.GetAsync(Root)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.Client.GetAsync(Root)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await customer.SendAsync(HttpMethod.Post, Root, new { phone = Mobile(), reason = "FakeOrder" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await visitor.SendAsync(HttpMethod.Post, Root, new { phone = Mobile(), reason = "FakeOrder" })).StatusCode);
    }
}
