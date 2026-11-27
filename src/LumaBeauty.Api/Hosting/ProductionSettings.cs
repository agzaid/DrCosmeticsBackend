namespace LumaBeauty.Api.Hosting;

/// <summary>
/// Fail-fast validation of settings that are only safe to default in Development. Every problem is reported at
/// once so an operator fixes the configuration in one pass instead of one restart per mistake.
/// </summary>
public static class ProductionSettings
{
    public const int MinimumSigningKeyLength = 32;

    public static IReadOnlyList<string> Validate(IConfiguration configuration, IHostEnvironment environment)
    {
        var problems = new List<string>();

        if (environment.IsDevelopment())
        {
            return problems;
        }

        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("Default")))
        {
            problems.Add("ConnectionStrings:Default is required.");
        }

        var signingKey = configuration["Quotes:SigningKey"];
        if (string.IsNullOrWhiteSpace(signingKey) || signingKey.Length < MinimumSigningKeyLength)
        {
            problems.Add(
                $"Quotes:SigningKey is required and must be at least {MinimumSigningKeyLength} characters (use 64 random hex characters).");
        }

        RequireDurableFolder(configuration, environment, "DataProtection:KeysPath", problems,
            "it holds the key ring that signs sign-in cookies; losing it signs every user out");
        // Uploads default to uploads inside the application folder so they sit beside the site files in the host's
        // file manager. An explicit RootPath must still be absolute. A redeploy that wipes the site folder must
        // preserve uploads (or point RootPath elsewhere).
        var storageRoot = configuration["FileStorage:RootPath"];
        if (!string.IsNullOrWhiteSpace(storageRoot) && !Path.IsPathFullyQualified(storageRoot))
        {
            problems.Add("FileStorage:RootPath must be an absolute path, or empty to use uploads under the application.");
        }

        var allowedHosts = configuration["AllowedHosts"];
        if (string.IsNullOrWhiteSpace(allowedHosts) || allowedHosts.Split(';').Any(host => host.Trim() == "*"))
        {
            problems.Add("AllowedHosts must list the site's host names (for example 'shop.example.com'), not '*'.");
        }

        if (configuration.GetValue<bool>("DemoSeed:Enabled"))
        {
            problems.Add("DemoSeed:Enabled must be false: demo accounts are created only in Development.");
        }

        // Optional feature, so unset is fine; but a link that carries a live token must not travel over plain http.
        var resetLinkBase = configuration["PasswordReset:LinkBaseUrl"];
        if (!string.IsNullOrWhiteSpace(resetLinkBase)
            && !(Uri.TryCreate(resetLinkBase.Trim(), UriKind.Absolute, out var resetLink)
                 && resetLink.Scheme == Uri.UriSchemeHttps))
        {
            problems.Add(
                "PasswordReset:LinkBaseUrl must be an absolute https address (for example 'https://shop.example.com'): "
                + "the reset link carries a live token.");
        }

        return problems;
    }

    private static void RequireDurableFolder(
        IConfiguration configuration,
        IHostEnvironment environment,
        string key,
        List<string> problems,
        string reason)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            problems.Add($"{key} is required ({reason}).");
            return;
        }

        if (!Path.IsPathFullyQualified(value))
        {
            problems.Add($"{key} must be an absolute path.");
            return;
        }

        var folder = Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var application = Path.GetFullPath(environment.ContentRootPath).TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        if (folder.StartsWith(application, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"{key} must be outside the application folder ({reason}); a redeploy replaces that folder.");
        }
    }
}
