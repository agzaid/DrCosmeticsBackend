using System.Text.RegularExpressions;

namespace LumaBeauty.LegacyData;

/// <summary>
/// Every line the tool prints goes through here so a connection-string password can never reach a console,
/// a log or a report: <c>Password=</c>/<c>Pwd=</c> values are masked wherever they appear, and any password
/// the tool has been given is also masked when it shows up on its own (for example inside a driver message).
/// </summary>
internal sealed partial class ToolOutput
{
    private const string Mask = "****";

    private readonly TextWriter _output;
    private readonly TextWriter _error;
    private readonly List<string> _secrets = new();

    public ToolOutput(TextWriter output, TextWriter error)
    {
        _output = output;
        _error = error;
    }

    [GeneratedRegex(
        """(?<key>\b(?:password|pwd)\s*=\s*)(?<value>"[^"]*"|'[^']*'|[^;]*)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasswordPair();

    /// <summary>Registers the passwords inside a connection string so they are masked in any later output.</summary>
    public void Learn(string connectionString)
    {
        foreach (Match match in PasswordPair().Matches(connectionString))
        {
            var value = match.Groups["value"].Value.Trim().Trim('"', '\'');
            if (value.Length > 0 && !_secrets.Contains(value, StringComparer.Ordinal))
            {
                _secrets.Add(value);
                _secrets.Sort((left, right) => right.Length.CompareTo(left.Length));
            }
        }
    }

    public string Redact(string text)
    {
        var masked = PasswordPair().Replace(text, match => match.Groups["key"].Value + Mask);
        foreach (var secret in _secrets)
        {
            masked = masked.Replace(secret, Mask, StringComparison.Ordinal);
        }

        return masked;
    }

    public void Line(string text = "") => _output.WriteLine(Redact(text));

    public void Error(string text) => _error.WriteLine(Redact(text));
}
