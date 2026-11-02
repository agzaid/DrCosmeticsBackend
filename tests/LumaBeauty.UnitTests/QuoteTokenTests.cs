using LumaBeauty.Application.Common;
using LumaBeauty.Infrastructure.Checkout;

namespace LumaBeauty.UnitTests;

public sealed class QuoteTokenTests
{
    private static QuoteTokenService Service(string key = "test-signing-key-0123456789abcdef") =>
        new(new QuoteSigningKey(key));

    private static QuotePayload Payload() => new(
        new[] { new QuotePayloadLine("var-1-2", 1, 380m, 380m) },
        380m,
        57m,
        "WELCOME15",
        50m,
        373m,
        "EGP",
        new DateTime(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc),
        new DateTime(2026, 10, 31, 12, 15, 0, DateTimeKind.Utc));

    [Fact]
    public void Round_trip_preserves_values()
    {
        var token = Service().Create(Payload());

        Assert.True(Service().TryRead(token, out var payload));
        Assert.NotNull(payload);
        Assert.Equal(373m, payload!.Total);
        Assert.Equal(57m, payload.DiscountAmount);
        Assert.Equal("WELCOME15", payload.AppliedDiscountCode);
        Assert.Single(payload.Lines);
        Assert.Equal("var-1-2", payload.Lines[0].VariantId);
    }

    [Fact]
    public void Tampered_payload_is_rejected()
    {
        var token = Service().Create(Payload());
        var parts = token.Split('.');
        var tampered = parts[1];
        tampered = (tampered[0] == 'A' ? 'B' : 'A') + tampered[1..];

        Assert.False(Service().TryRead($"{parts[0]}.{tampered}.{parts[2]}", out _));
    }

    [Fact]
    public void Different_signing_key_is_rejected()
    {
        var token = Service("key-one-0123456789abcdefghij").Create(Payload());
        Assert.False(Service("key-two-0123456789abcdefghij").TryRead(token, out _));
    }

    [Fact]
    public void Malformed_tokens_are_rejected()
    {
        Assert.False(Service().TryRead(null, out _));
        Assert.False(Service().TryRead("", out _));
        Assert.False(Service().TryRead("not-a-token", out _));
        Assert.False(Service().TryRead("v2.abc.def", out _));
    }
}
