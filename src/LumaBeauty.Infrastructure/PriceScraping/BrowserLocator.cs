namespace LumaBeauty.Infrastructure.PriceScraping;

/// <summary>
/// Finds the Chrome or Edge the price scraper drives. Only a browser that is already installed is ever used: downloading
/// one on a production host would fetch and run code nobody reviewed.
/// </summary>
public static class BrowserLocator
{
    /// <summary>
    /// The configured executable when it exists; otherwise the first installed Chrome, Edge or Chromium found in the usual
    /// places; null when there is none. A configured path that does not exist yields null instead of falling back, because
    /// silently running some other browser would hide a misconfiguration.
    /// </summary>
    public static string? Find(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var configured = configuredPath.Trim();
            return File.Exists(configured) ? configured : null;
        }

        foreach (var candidate in Candidates())
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static IEnumerable<string> Candidates()
    {
        if (OperatingSystem.IsWindows())
        {
            var programFiles = Environment.GetEnvironmentVariable("ProgramFiles");
            var programFilesX86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            var localAppData = Environment.GetEnvironmentVariable("LocalAppData");

            foreach (var root in new[] { programFiles, programFilesX86, localAppData })
            {
                if (!string.IsNullOrEmpty(root))
                {
                    yield return Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe");
                }
            }

            foreach (var root in new[] { programFilesX86, programFiles })
            {
                if (!string.IsNullOrEmpty(root))
                {
                    yield return Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe");
                }
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
            yield return "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge";
        }
        else
        {
            yield return "/usr/bin/google-chrome";
            yield return "/usr/bin/google-chrome-stable";
            yield return "/usr/bin/chromium";
            yield return "/usr/bin/chromium-browser";
            yield return "/usr/bin/microsoft-edge";
            yield return "/snap/bin/chromium";
        }
    }
}
