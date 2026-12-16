namespace JobRadar.Data;

/// <summary>
/// SQL text with its bound parameter values. Only <see cref="SqlHandler"/> creates one, so every
/// value reaches SQLite as a parameter ($p0, $p1, ...) and never as part of the text.
/// </summary>
public sealed class Sql
{
    internal Sql(string text, IReadOnlyList<object> values)
    {
        Text = text;
        Values = values;
    }

    /// <summary>The SQL text, with $p0, $p1, ... where the values go.</summary>
    public string Text { get; }

    /// <summary>The values for $p0, $p1, ... in order; null is stored as <see cref="DBNull.Value"/>.</summary>
    internal IReadOnlyList<object> Values { get; }

    internal static string ParameterName(int index) => "$p" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
