using System.Text;

namespace Spellbook.Core.Csv;

/// <summary>解析した 1 行。</summary>
/// <param name="LineNumber">1 起点の行番号。引用符内の改行は行番号を進めない。</param>
/// <param name="Fields">フィールドの値。引用の解除まで済んでいる。</param>
public sealed record CsvRecord(int LineNumber, IReadOnlyList<string> Fields);

/// <summary>
/// RFC 4180 の CSV を読む。
/// </summary>
/// <remarks>
/// BOM の有無を問わず受け付け、改行は CRLF / LF の両方を認める。空行は読み飛ばす。
/// 引用符の中では <c>""</c> が <c>"</c> 1 文字を表し、改行とカンマをそのまま含められる。
/// </remarks>
public static class CsvTextReader
{
    /// <summary>
    /// テキスト全体をレコード列へ分解する。引用符の不整合があれば <paramref name="error"/> を返す。
    /// </summary>
    public static bool TryRead(string text, out List<CsvRecord> records, out CsvValidationError? error)
    {
        ArgumentNullException.ThrowIfNull(text);

        records = [];
        error = null;

        // BOM は先頭 1 文字として現れるため取り除く。
        var index = text.Length > 0 && text[0] == '﻿' ? 1 : 0;
        var lineNumber = 1;

        var fields = new List<string>();
        var field = new StringBuilder();
        var recordStartLine = 1;
        var hasContent = false;

        while (index < text.Length)
        {
            var c = text[index];

            if (c == '"')
            {
                hasContent = true;
                index++;
                if (!TryReadQuoted(text, ref index, ref lineNumber, field, out error))
                {
                    return false;
                }

                // 引用の直後はフィールド区切りか行末でなければならない。
                if (index < text.Length && text[index] is not (',' or '\r' or '\n'))
                {
                    error = new CsvValidationError(
                        CsvValidationErrorKind.MalformedCsv,
                        lineNumber,
                        null,
                        "引用符で囲んだ値の後に文字が続いています。");
                    return false;
                }

                continue;
            }

            if (c == ',')
            {
                hasContent = true;
                fields.Add(field.ToString());
                field.Clear();
                index++;
                continue;
            }

            if (c is '\r' or '\n')
            {
                index += c == '\r' && index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1;

                if (hasContent)
                {
                    fields.Add(field.ToString());
                    field.Clear();
                    records.Add(new CsvRecord(recordStartLine, fields));
                    fields = [];
                }

                lineNumber++;
                recordStartLine = lineNumber;
                hasContent = false;
                continue;
            }

            hasContent = true;
            field.Append(c);
            index++;
        }

        if (hasContent)
        {
            fields.Add(field.ToString());
            records.Add(new CsvRecord(recordStartLine, fields));
        }

        return true;
    }

    private static bool TryReadQuoted(
        string text,
        ref int index,
        ref int lineNumber,
        StringBuilder field,
        out CsvValidationError? error)
    {
        error = null;

        while (index < text.Length)
        {
            var c = text[index];

            if (c == '"')
            {
                if (index + 1 < text.Length && text[index + 1] == '"')
                {
                    field.Append('"');
                    index += 2;
                    continue;
                }

                index++;
                return true;
            }

            // 引用符の中の改行は値の一部。行番号はレコードの開始行を保つため進めない。
            field.Append(c);
            index++;
        }

        error = new CsvValidationError(
            CsvValidationErrorKind.MalformedCsv,
            lineNumber,
            null,
            "引用符が閉じられていません。");
        return false;
    }
}
