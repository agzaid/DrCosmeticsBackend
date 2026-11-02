namespace LumaBeauty.Domain.Common;

/// <summary>
/// Bilingual text stored as two Unicode columns (En/Ar). Mirrors the frontend's
/// <c>{ en: string; ar: string }</c> contract exactly.
/// </summary>
public sealed class LocalizedText : IEquatable<LocalizedText>
{
    public string En { get; private set; } = string.Empty;
    public string Ar { get; private set; } = string.Empty;

    private LocalizedText()
    {
    }

    private LocalizedText(string en, string ar)
    {
        En = en;
        Ar = ar;
    }

    public static LocalizedText Create(string? en, string? ar) => new(en ?? string.Empty, ar ?? string.Empty);

    public static LocalizedText Empty { get; } = new();

    public bool Equals(LocalizedText? other) =>
        other is not null && En == other.En && Ar == other.Ar;

    public override bool Equals(object? obj) => Equals(obj as LocalizedText);

    public override int GetHashCode() => HashCode.Combine(En, Ar);

    public override string ToString() => En;
}
