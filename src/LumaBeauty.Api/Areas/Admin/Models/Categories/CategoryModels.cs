using System.ComponentModel.DataAnnotations;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;

namespace LumaBeauty.Api.Areas.Admin.Models.Categories;

/// <summary>An English and Arabic text pair, posted as <c>Name.En</c> / <c>Name.Ar</c> and so on.</summary>
public sealed class LocalizedFormText
{
    public string? En { get; set; }

    public string? Ar { get; set; }
}

/// <summary>
/// The category form, for creating and for editing. The lengths are the database's; the other rules (a free slug,
/// what counts as an image address) live in the handlers. The form carries only an address: a picture is uploaded
/// to the files API by the page before it is saved, and <see cref="ImageUrl"/> is what comes back.
/// </summary>
public sealed class CategoryFormModel
{
    [Required(ErrorMessage = "Enter the category's address name (slug).")]
    [StringLength(64, ErrorMessage = "The slug is at most 64 characters.")]
    public string? Slug { get; set; }

    public LocalizedFormText Name { get; set; } = new();

    public LocalizedFormText Description { get; set; } = new();

    [Required(ErrorMessage = "Enter the icon name.")]
    [StringLength(64, ErrorMessage = "The icon name is at most 64 characters.")]
    public string? IconName { get; set; }

    [StringLength(500, ErrorMessage = "The image address is at most 500 characters.")]
    public string? ImageUrl { get; set; }

    public bool Active { get; set; } = true;

    public CategoryWriteDto ToWriteDto() => new(
        Slug,
        new LocalizedDto(Name.En ?? string.Empty, Name.Ar ?? string.Empty),
        new LocalizedDto(Description.En ?? string.Empty, Description.Ar ?? string.Empty),
        IconName,
        ImageUrl,
        Active);

    public static CategoryFormModel From(CategoryAdminDto category) => new()
    {
        Slug = category.Slug,
        Name = new LocalizedFormText { En = category.Name.En, Ar = category.Name.Ar },
        Description = new LocalizedFormText { En = category.Description.En, Ar = category.Description.Ar },
        IconName = category.IconName,
        ImageUrl = category.ImageUrl,
        Active = category.Active
    };
}

public sealed record CategoryIndexModel(IReadOnlyList<CategoryAdminDto> Categories);

public sealed record CategoryEditModel(CategoryFormModel Form, CategoryAdminDto Category);
