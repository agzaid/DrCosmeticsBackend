using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;

namespace LumaBeauty.Api.Hosting;

/// <summary>
/// Sign-in, antiforgery and other cookies are protected with the data-protection key ring. Outside Development
/// the ring is persisted to a folder that survives deployments and recycles, and is encrypted at rest.
/// </summary>
public static class DataProtectionSetup
{
    public const string ApplicationName = "LumaBeauty";

    public static IServiceCollection AddLumaDataProtection(
        this IServiceCollection services, IConfiguration configuration)
    {
        var keysPath = configuration["DataProtection:KeysPath"];
        if (string.IsNullOrWhiteSpace(keysPath))
        {
            // Development keeps the framework default (per-user key ring).
            return services;
        }

        Directory.CreateDirectory(keysPath);

        var builder = services
            .AddDataProtection()
            .SetApplicationName(ApplicationName)
            .PersistKeysToFileSystem(new DirectoryInfo(keysPath));

        var thumbprint = configuration["DataProtection:CertificateThumbprint"];
        if (!string.IsNullOrWhiteSpace(thumbprint))
        {
            builder.ProtectKeysWithCertificate(FindCertificate(thumbprint));
        }
        else if (OperatingSystem.IsWindows())
        {
            // Machine scope works for an IIS application-pool identity that has no loaded user profile.
            builder.ProtectKeysWithDpapi(protectToLocalMachine: true);
        }

        return services;
    }

    private static X509Certificate2 FindCertificate(string thumbprint)
    {
        foreach (var location in new[] { StoreLocation.LocalMachine, StoreLocation.CurrentUser })
        {
            using var store = new X509Store(StoreName.My, location);
            store.Open(OpenFlags.ReadOnly);
            var matches = store.Certificates.Find(
                X509FindType.FindByThumbprint, thumbprint.Replace(" ", string.Empty), validOnly: false);
            if (matches.Count > 0)
            {
                return matches[0];
            }
        }

        throw new InvalidOperationException(
            "DataProtection:CertificateThumbprint does not match a certificate in the LocalMachine or CurrentUser personal store.");
    }
}
