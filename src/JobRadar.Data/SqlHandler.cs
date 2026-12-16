using System.Runtime.CompilerServices;
using System.Text;

namespace JobRadar.Data;

/// <summary>
/// Turns an interpolated string into <see cref="Sql"/>: literal parts become the SQL text and every
/// hole becomes a bound parameter. Only the typed overloads below exist (no generic one), so a value
/// of any other type, or a format specifier, does not compile.
/// </summary>
[InterpolatedStringHandler]
public ref struct SqlHandler
{
    private readonly StringBuilder _text;
    private readonly List<object> _values;

    public SqlHandler(int literalLength, int formattedCount)
    {
        _text = new StringBuilder(literalLength + (formattedCount * 4));
        _values = new List<object>(formattedCount);
    }

    public readonly void AppendLiteral(string value) => _text.Append(value);

    public readonly void AppendFormatted(long value) => Bind(value);

    public readonly void AppendFormatted(int value) => Bind(value);

    public readonly void AppendFormatted(bool value) => Bind(value);

    public readonly void AppendFormatted(double value) => Bind(value);

    public readonly void AppendFormatted(string? value) => Bind(value);

    public readonly void AppendFormatted(byte[]? value) => Bind(value);

    public readonly void AppendFormatted(long? value) => Bind(value);

    public readonly void AppendFormatted(int? value) => Bind(value);

    public readonly void AppendFormatted(bool? value) => Bind(value);

    public readonly void AppendFormatted(double? value) => Bind(value);

    public readonly Sql ToSql() => new(_text.ToString(), _values.ToArray());

    private readonly void Bind(object? value)
    {
        _text.Append(Sql.ParameterName(_values.Count));
        _values.Add(value ?? DBNull.Value);
    }
}
