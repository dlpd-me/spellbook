using System.Text;

namespace Spellbook.Core.Csv;

/// <summary>
/// RFC 4180 の CSV を書く。改行は CRLF 固定。
/// </summary>
public static class CsvTextWriter
{
    public const string LineBreak = "\r\n";

    /// <summary>
    /// 1 行分のフィールドを CSV の 1 行にする。末尾に CRLF を付ける。
    /// </summary>
    public static string WriteRecord(IReadOnlyList<string> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);

        var builder = new StringBuilder();
        for (var i = 0; i < fields.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            AppendField(builder, fields[i]);
        }

        builder.Append(LineBreak);
        return builder.ToString();
    }

    /// <summary>
    /// 値をエスケープして追記する。<c>,</c> <c>"</c> 改行のいずれかを含む場合だけ引用する。
    /// </summary>
    public static void AppendField(StringBuilder builder, string value)
    {
        ArgumentNullException.ThrowIfNull(builder);
        value ??= string.Empty;

        var needsQuotes = value.AsSpan().IndexOfAny(",\"\r\n") >= 0;
        if (!needsQuotes)
        {
            builder.Append(value);
            return;
        }

        builder.Append('"');
        foreach (var c in value)
        {
            if (c == '"')
            {
                builder.Append('"');
            }

            builder.Append(c);
        }

        builder.Append('"');
    }
}
