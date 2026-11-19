using System.ComponentModel.DataAnnotations;
using LumaBeauty.Application.Administration;

namespace LumaBeauty.Api.Areas.Admin.Models.Brands;

/// <summary>
/// The brand form, for creating and for editing. The lengths are the database's; the other rules (a unique name, what
/// counts as an image address) live in the handlers. The form carries only an address: a logo is uploaded to the
/// files API by the page before it is saved, and <see cref="LogoUrl"/> is what comes back.
/// </summary>
public sealed class BrandFormModel
{
    [Required(ErrorMessage = "Enter the brand name.")]
    [StringLength(200, ErrorMessage = "A brand name is at most 200 characters.")]
    public string? Name { get; set; }

    [StringLength(120, ErrorMessage = "The origin is at most 120 characters.")]
    public string? Origin { get; set; }

    [StringLength(500, ErrorMessage = "The logo address is at most 500 characters.")]
    public string? LogoUrl { get; set; }

    public BrandWriteDto ToWriteDto() => new(Name, Origin, LogoUrl);

    public static BrandFormModel From(BrandAdminDto brand) => new()
    {
        Name = brand.Name,
        Origin = brand.Origin,
        LogoUrl = brand.LogoUrl
    };
}

public sealed record BrandIndexModel(IReadOnlyList<BrandAdminDto> Brands);

public sealed record BrandEditModel(BrandFormModel Form, BrandAdminDto Brand);
