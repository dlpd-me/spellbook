using System.Globalization;
using System.Text;
using Spellbook.Core.Domain;

namespace Spellbook.Core.Csv;

/// <summary>
/// お気に入りの CSV（要件「お気に入り」の管理画面）。
/// </summary>
/// <remarks>
/// <para>
/// **Recent Files の CSV とは別の形式・別の導線**（要件）。あちらは同期で作られた
/// レコードの写しで、こちらは利用者が手で作った登録。列も意味も重ならない。
/// </para>
/// <para>
/// **解析に失敗したら 1 件も返さない**（要件）。途中まで取り込んだ状態を残さない。
/// </para>
/// </remarks>
public static class FavoriteCsv
{
    public const string DisplayNameColumn = "display_name";
    public const string TargetPathColumn = "target_path";
    public const string TargetKindColumn = "target_kind";
    public const string TagsColumn = "tags";

    /// <summary>列の並び。**読み込みは並びに依らず見出しで対応させる。**</summary>
    public static IReadOnlyList<string> Columns { get; } =
        [DisplayNameColumn, TargetPathColumn, TargetKindColumn, TagsColumn];

    /// <summary>
    /// CSV の中のタグの区切り。
    /// </summary>
    /// <remarks>
    /// **保存時の <c>U+001F</c>とは別。**CSV は人が開いて編集する形式なので、
    /// 制御文字を書かない。読み込みで <see cref="FavoriteTags"/> に通すため、
    /// この区切りがタグに混ざっても列の構造は壊れない。
    /// </remarks>
    public const char TagSeparator = ';';

    public static string Write(IReadOnlyList<FavoriteEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var builder = new StringBuilder();
        builder.Append(CsvTextWriter.WriteRecord(Columns));

        foreach (var entry in entries)
        {
            builder.Append(CsvTextWriter.WriteRecord(
            [
                entry.DisplayName,
                entry.TargetPath,
                entry.TargetKind == TargetKind.Folder ? "folder" : "file",
                string.Join(TagSeparator, entry.Tags),
            ]));
        }

        return builder.ToString();
    }

    /// <summary>
    /// CSV を読む。
    /// </summary>
    /// <param name="entries">読めた登録。**並びは行順**。</param>
    /// <param name="error">失敗の内容。成功時は <c>null</c>。</param>
    /// <returns>読めたか。**失敗したときは <paramref name="entries"/> を空にする。**</returns>
    public static bool TryRead(
        string? text,
        out List<FavoriteEntry> entries,
        out CsvValidationError? error)
    {
        entries = [];

        if (!CsvTextReader.TryRead(text ?? string.Empty, out var records, out error))
        {
            return false;
        }

        if (records.Count == 0)
        {
            error = new CsvValidationError(
                CsvValidationErrorKind.MissingRequiredColumn, 1, null, "見出し行がありません。");
            return false;
        }

        if (!TryMapHeader(records[0], out var columns, out error))
        {
            return false;
        }

        var parsed = new List<FavoriteEntry>();

        foreach (var record in records.Skip(1))
        {
            // 空行は読み飛ばす。末尾の改行で 1 行増えることがある。
            if (record.Fields.Count == 1 && record.Fields[0].Length == 0)
            {
                continue;
            }

            if (!TryReadRow(record, columns, out var entry, out error))
            {
                // **1 件でも失敗したら何も返さない**（要件）。
                entries = [];
                return false;
            }

            parsed.Add(entry with { SortOrder = parsed.Count });
        }

        entries = parsed;
        error = null;
        return true;
    }

    /// <summary>見出しから列の位置を取る。**並びには依らない。**</summary>
    private static bool TryMapHeader(
        CsvRecord header,
        out Dictionary<string, int> columns,
        out CsvValidationError? error)
    {
        columns = [];

        for (var i = 0; i < header.Fields.Count; i++)
        {
            var name = header.Fields[i].Trim().ToLowerInvariant();
            if (name.Length > 0)
            {
                columns[name] = i;
            }
        }

        foreach (var required in new[] { DisplayNameColumn, TargetPathColumn })
        {
            if (!columns.ContainsKey(required))
            {
                error = new CsvValidationError(
                    CsvValidationErrorKind.MissingRequiredColumn,
                    header.LineNumber,
                    required,
                    $"列 {required} がありません。");
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool TryReadRow(
        CsvRecord record,
        Dictionary<string, int> columns,
        out FavoriteEntry entry,
        out CsvValidationError? error)
    {
        entry = null!;

        var name = Field(record, columns, DisplayNameColumn);
        var path = Field(record, columns, TargetPathColumn);

        if (string.IsNullOrWhiteSpace(name))
        {
            error = new CsvValidationError(
                CsvValidationErrorKind.MissingRequiredValue,
                record.LineNumber,
                DisplayNameColumn,
                $"{DisplayNameColumn} が空です。");
            return false;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            error = new CsvValidationError(
                CsvValidationErrorKind.MissingRequiredValue,
                record.LineNumber,
                TargetPathColumn,
                $"{TargetPathColumn} が空です。");
            return false;
        }

        if (!TryReadKind(Field(record, columns, TargetKindColumn), out var kind))
        {
            error = new CsvValidationError(
                CsvValidationErrorKind.InvalidEnumValue,
                record.LineNumber,
                TargetKindColumn,
                $"{TargetKindColumn} は file か folder で指定します。");
            return false;
        }

        var tags = Field(record, columns, TagsColumn)
            .Split(TagSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // **対象の存在は確かめない**（要件）。まだ無い場所を先回りして登録できる。
        entry = FavoriteEntry.Create(name, path, kind, tags);
        error = null;
        return true;
    }

    /// <summary>
    /// 種別を読む。
    /// </summary>
    /// <remarks>
    /// **空欄はファイルとみなす。**手で書いた CSV で省かれやすく、弾くと使いにくい。
    /// フォルダを登録したい場合は明示させる。
    /// </remarks>
    private static bool TryReadKind(string value, out TargetKind kind)
    {
        kind = TargetKind.File;

        var text = value.Trim();
        if (text.Length == 0 || string.Equals(text, "file", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(text, "folder", StringComparison.OrdinalIgnoreCase))
        {
            kind = TargetKind.Folder;
            return true;
        }

        return false;
    }

    /// <summary>列を取り出す。**行が短くても落ちない**（末尾の空欄が省かれることがある）。</summary>
    private static string Field(CsvRecord record, Dictionary<string, int> columns, string name) =>
        columns.TryGetValue(name, out var index) && index < record.Fields.Count
            ? record.Fields[index]
            : string.Empty;
}
