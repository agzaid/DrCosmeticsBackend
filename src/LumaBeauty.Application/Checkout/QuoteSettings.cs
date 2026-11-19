namespace LumaBeauty.Application.Checkout;

/// <summary>The quote lifetime stays configuration: it is an operational timeout, not store pricing.</summary>
public sealed record QuoteSettings(int QuoteLifetimeMinutes = 15);
