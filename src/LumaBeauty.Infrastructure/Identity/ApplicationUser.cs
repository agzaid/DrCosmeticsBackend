using Microsoft.AspNetCore.Identity;

namespace LumaBeauty.Infrastructure.Identity;

public sealed class ApplicationUser : IdentityUser
{
    public string FullName { get; set; } = string.Empty;
    public string? MobileNumber { get; set; }
}
