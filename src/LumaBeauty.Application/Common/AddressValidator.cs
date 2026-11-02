using System.Text.RegularExpressions;

namespace LumaBeauty.Application.Common;

public sealed record AddressInput(
    string? FullName,
    string? MobileNumber,
    string? Governorate,
    string? City,
    string? StreetAddress,
    string? BuildingApt = null,
    string? DeliveryNotes = null);

/// <summary>
/// Port of <c>validateShippingAddress</c> from the frontend. Messages are preserved verbatim for
/// compatibility; the caller also receives stable error codes for localized UI text.
/// </summary>
public static partial class AddressValidator
{
    public const string FullNameMessage = "Full name must be at least 3 characters";
    public const string MobileMessage = "Please enter a valid 11-digit Egyptian mobile number (e.g., 01012345678)";
    public const string GovernorateMessage = "Please select a governorate";
    public const string CityMessage = "Please enter your city/district";
    public const string StreetMessage = "Please enter a detailed street address";

    [GeneratedRegex(@"^01[0125][0-9]{8}$")]
    private static partial Regex EgyptianMobile();

    public static bool IsValidMobile(string? phone)
    {
        if (phone is null)
        {
            return false;
        }

        var cleaned = phone.Replace(" ", string.Empty)
            .Replace("-", string.Empty)
            .Replace("(", string.Empty)
            .Replace(")", string.Empty);

        return EgyptianMobile().IsMatch(cleaned);
    }

    public static Dictionary<string, string[]> Validate(AddressInput address)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(address.FullName) || address.FullName.Trim().Length < 3)
        {
            errors["fullName"] = new[] { FullNameMessage };
        }

        if (!IsValidMobile(address.MobileNumber))
        {
            errors["mobileNumber"] = new[] { MobileMessage };
        }

        if (string.IsNullOrWhiteSpace(address.Governorate) || address.Governorate.Trim().Length < 2)
        {
            errors["governorate"] = new[] { GovernorateMessage };
        }

        if (string.IsNullOrWhiteSpace(address.City) || address.City.Trim().Length < 2)
        {
            errors["city"] = new[] { CityMessage };
        }

        if (string.IsNullOrWhiteSpace(address.StreetAddress) || address.StreetAddress.Trim().Length < 5)
        {
            errors["streetAddress"] = new[] { StreetMessage };
        }

        return errors;
    }
}
