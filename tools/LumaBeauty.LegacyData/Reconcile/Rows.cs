using System.Globalization;

namespace LumaBeauty.LegacyData.Reconcile;

/// <summary>
/// One entity as plain column/value pairs. Values are string, decimal, int, long, bool, DateTime (UTC) or null,
/// whether they came from the source document (expected) or from SQL Server (actual).
/// </summary>
internal sealed class Row
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

    public IEnumerable<KeyValuePair<string, object?>> Fields => _values;

    public Row Set(string column, object? value)
    {
        _values[column] = value;
        return this;
    }

    public bool TryGet(string column, out object? value) => _values.TryGetValue(column, out value);

    public static string Show(object? value) => value switch
    {
        null => "NULL",
        string text => "'" + (text.Length > 70 ? text[..70] + "..." : text) + "'",
        DateTime moment => moment.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture),
        bool flag => flag ? "true" : "false",
        decimal amount => amount.ToString("0.00##", CultureInfo.InvariantCulture),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}

/// <summary>A keyed collection of rows that remembers insertion order and any key that appeared twice.</summary>
internal sealed class RowSet
{
    private readonly Dictionary<string, Row> _rows = new(StringComparer.Ordinal);
    private readonly List<string> _keys = new();
    private readonly List<string> _duplicates = new();

    public RowSet(string name)
    {
        Name = name;
    }

    public string Name { get; }

    public int Count => _keys.Count;

    public IReadOnlyList<string> Keys => _keys;

    public IReadOnlyList<string> DuplicateKeys => _duplicates;

    public Row? Find(string key) => _rows.GetValueOrDefault(key);

    public void Add(string key, Row row)
    {
        if (_rows.TryAdd(key, row))
        {
            _keys.Add(key);
        }
        else
        {
            _duplicates.Add(key);
        }
    }
}
