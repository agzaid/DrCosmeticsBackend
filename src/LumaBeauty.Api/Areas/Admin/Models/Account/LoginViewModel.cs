using System.ComponentModel.DataAnnotations;

namespace LumaBeauty.Api.Areas.Admin.Models.Account;

public sealed class LoginViewModel
{
    [Required(ErrorMessage = "Enter your email address.")]
    [EmailAddress(ErrorMessage = "Enter a valid email address.")]
    public string? Email { get; set; }

    [Required(ErrorMessage = "Enter your password.")]
    [DataType(DataType.Password)]
    public string? Password { get; set; }

    /// <summary>Keeps the session across browser restarts. Off by default: an admin session is a short one.</summary>
    public bool RememberMe { get; set; }

    public string? ReturnUrl { get; set; }
}
