namespace LumaBeauty.Application.UseCases.Checkout.Common;

public static class CheckoutScope
{
    public static string? Build(string? customerId, string? guestSessionId) =>
        !string.IsNullOrEmpty(customerId) ? $"customer:{customerId}"
        : !string.IsNullOrEmpty(guestSessionId) ? $"guest:{guestSessionId}"
        : null;
}
