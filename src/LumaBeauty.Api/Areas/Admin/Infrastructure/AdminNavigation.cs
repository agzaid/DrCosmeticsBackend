using System.Reflection;
using LumaBeauty.Api.Areas.Admin.Controllers;

namespace LumaBeauty.Api.Areas.Admin.Infrastructure;

/// <summary>
/// Puts a controller in the sidebar. The menu is built from these attributes, so adding a module to the area never
/// means editing the layout, and a module that does not exist has no dead link.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AdminNavAttribute : Attribute
{
    /// <param name="title">The link text.</param>
    /// <param name="icon">A Bootstrap Icons name without the <c>bi-</c> prefix, for example <c>box-seam</c>.</param>
    /// <param name="order">
    /// Sorts the entry. Entries sharing a <see cref="Group"/> are listed by order and the groups by their first entry,
    /// so the number also places the whole group.
    /// </param>
    public AdminNavAttribute(string title, string icon, int order)
    {
        Title = title;
        Icon = icon;
        Order = order;
    }

    public string Title { get; }

    public string Icon { get; }

    public int Order { get; }

    /// <summary>The heading above the entry. Entries without one stand alone at the top of the menu.</summary>
    public string? Group { get; init; }
}

public sealed record AdminNavItem(string Title, string Icon, string Controller, int Order, string? Group);

public sealed record AdminNavGroup(string? Heading, IReadOnlyList<AdminNavItem> Items);

/// <summary>The sidebar, discovered once from the <see cref="AdminNavAttribute"/> on the area's controllers.</summary>
public sealed class AdminNavigation
{
    public AdminNavigation()
    {
        Groups = typeof(AdminControllerBase).Assembly.GetTypes()
            .Where(type => type is { IsAbstract: false } && type.IsSubclassOf(typeof(AdminControllerBase)))
            .Select(type => (Type: type, Nav: type.GetCustomAttribute<AdminNavAttribute>()))
            .Where(entry => entry.Nav is not null)
            .Select(entry => new AdminNavItem(
                entry.Nav!.Title,
                entry.Nav.Icon,
                entry.Type.Name[..^"Controller".Length],
                entry.Nav.Order,
                entry.Nav.Group))
            .GroupBy(item => item.Group)
            .OrderBy(group => group.Min(item => item.Order))
            .Select(group => new AdminNavGroup(group.Key, group.OrderBy(item => item.Order).ToList()))
            .ToList();
    }

    public IReadOnlyList<AdminNavGroup> Groups { get; }
}
