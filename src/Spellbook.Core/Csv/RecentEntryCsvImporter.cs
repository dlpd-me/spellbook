using System.Collections.Immutable;
using System.Globalization;
using Spellbook.Core.Domain;
using Spellbook.Core.Text;
using Spellbook.Core.Time;

namespace Spellbook.Core.Csv;

/// <summary>解析できた 1 行。</summary>
/// <param name="LineNumber">CSV の行番号。</param>
/// <param name="Entry">省略列に既定値を適用した状態のレコード。派生列は計算済み。</param>
public sealed record CsvImportRow(int LineNumber, RecentEntry Entry);

/// <summary>
/// CSV インポートの解析結果。
/// </summary>
/// <param name="Rows">解析できた行。<see cref="Errors"/> が空でない場合は DB へ反映してはならない。</param>
/// <param name="PresentColumns">
/// ヘッダに存在した既知の列。**ヘッダに無い列だけが「省略」**であり、
/// ヘッダにあって値が空の場合は既定値で上書きする。
/// </param>
/// <param name="Errors">検証エラー。最大 <see cref="CsvFormat.MaxErrors"/> 件。</param>
/// <param name="ErrorsTruncated">エラーが上限に達して収集を打ち切ったか。</param>
public sealed record CsvImportResult(
    IReadOnlyList<CsvImportRow> Rows,
    ImmutableHashSet<string> PresentColumns,
    IReadOnlyList<CsvValidationError> Errors,
    bool ErrorsTruncated)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// CSV を解析・検証して <see cref="RecentEntry"/> の列へ変換する。
/// </summary>
/// <remarks>
/// 解析と検証をすべて終えてから書き込みを始める。1 行でもエラーがあれば DB を一切変更しない（要件）。
/// </remarks>
public static class RecentEntryCsvImporter
{
    /// <param name="text">CSV 全体。BOM の有無は問わない。</param>
    /// <param name="importedAt"><c>last_synced_at</c> が省略されたときに使う実行時刻。</param>
    public static CsvImportResult Parse(string text, DateTimeOffset importedAt)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (!CsvTextReader.TryRead(text, out var records, out var readError))
        {
            return Failed([readError!]);
        }

        if (records.Count == 0)
        {
            return Failed(
            [
                .. CsvFormat.RequiredColumns
                    .Order(StringComparer.Ordinal)
                    .Select(c => new CsvValidationError(
                        CsvValidationErrorKind.MissingRequiredColumn, 0, c, "ヘッダ行がありません。")),
            ]);
        }

        var header = records[0];
        var columnIndexes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Fields.Count; i++)
        {
            var name = header.Fields[i].Trim();

            // 未知の列は無視する。同名が重なった場合は最初のものを採る。
            if (CsvFormat.Columns.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                columnIndexes.TryAdd(name, i);
            }
        }

        var missingRequired = CsvFormat.RequiredColumns
            .Where(c => !columnIndexes.ContainsKey(c))
            .Order(StringComparer.Ordinal)
            .Select(c => new CsvValidationError(
                CsvValidationErrorKind.MissingRequiredColumn, header.LineNumber, c, "必須列がありません。"))
            .ToArray();

        if (missingRequired.Length > 0)
        {
            return Failed(missingRequired);
        }

        var presentColumns = columnIndexes.Keys
            .Select(k => CsvFormat.Columns.First(c => string.Equals(c, k, StringComparison.OrdinalIgnoreCase)))
            .ToImmutableHashSet(StringComparer.Ordinal);

        var dataRecords = records.Skip(1).ToList();
        if (dataRecords.Count > CsvFormat.MaxRows)
        {
            return Failed(
            [
                new CsvValidationError(
                    CsvValidationErrorKind.TooManyRows,
                    0,
                    null,
                    $"行数が上限 {CsvFormat.MaxRows:N0} を超えています（{dataRecords.Count:N0} 行）。"),
            ]);
        }

        var errors = new List<CsvValidationError>();
        var rows = new List<CsvImportRow>(dataRecords.Count);
        var seenIdentities = new HashSet<(int Date, string PathKey)>();
        var truncated = false;

        foreach (var record in dataRecords)
        {
            if (errors.Count >= CsvFormat.MaxErrors)
            {
                truncated = true;
                break;
            }

            var before = errors.Count;
            var entry = ParseRow(record, columnIndexes, header.Fields.Count, importedAt, errors);
            if (entry is null || errors.Count != before)
            {
                continue;
            }

            var identity = (entry.ShortcutCreatedDate, entry.TargetPathKey);
            if (!seenIdentities.Add(identity))
            {
                errors.Add(new CsvValidationError(
                    CsvValidationErrorKind.DuplicateIdentity,
                    record.LineNumber,
                    null,
                    $"突合キー（{entry.ShortcutCreatedDate} / {entry.TargetPath}）が CSV 内で重複しています。"));
                continue;
            }

            rows.Add(new CsvImportRow(record.LineNumber, entry));
        }

        return new CsvImportResult(rows, presentColumns, errors, truncated);

        static CsvImportResult Failed(IReadOnlyList<CsvValidationError> errors) =>
            new([], [], errors, false);
    }

    private static RecentEntry? ParseRow(
        CsvRecord record,
        Dictionary<string, int> columnIndexes,
        int headerFieldCount,
        DateTimeOffset importedAt,
        List<CsvValidationError> errors)
    {
        if (record.Fields.Count != headerFieldCount)
        {
            errors.Add(new CsvValidationError(
                CsvValidationErrorKind.MalformedCsv,
                record.LineNumber,
                null,
                $"列数がヘッダと一致しません（ヘッダ {headerFieldCount} 列、この行 {record.Fields.Count} 列）。"));
            return null;
        }

        var failed = false;

        string? Raw(string column) =>
            columnIndexes.TryGetValue(column, out var index) ? record.Fields[index] : null;

        string Required(string column)
        {
            var value = Raw(column) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(value))
            {
                errors.Add(new CsvValidationError(
                    CsvValidationErrorKind.MissingRequiredValue, record.LineNumber, column, "必須列の値が空です。"));
                failed = true;
            }

            return value;
        }

        DateTimeOffset RequiredDate(string column)
        {
            var value = Required(column);
            if (value.Length == 0)
            {
                return default;
            }

            if (!Timestamps.TryParseFlexible(value, out var parsed))
            {
                errors.Add(new CsvValidationError(
                    CsvValidationErrorKind.InvalidDateFormat, record.LineNumber, column, $"日時として解析できません: '{value}'"));
                failed = true;
                return default;
            }

            return parsed;
        }

        DateTimeOffset? OptionalDate(string column)
        {
            var value = Raw(column);
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            if (!Timestamps.TryParseFlexible(value, out var parsed))
            {
                errors.Add(new CsvValidationError(
                    CsvValidationErrorKind.InvalidDateFormat, record.LineNumber, column, $"日時として解析できません: '{value}'"));
                failed = true;
                return null;
            }

            return parsed;
        }

        int OptionalInt(string column)
        {
            var value = Raw(column);
            if (string.IsNullOrWhiteSpace(value))
            {
                return 0;
            }

            if (!int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                errors.Add(new CsvValidationError(
                    CsvValidationErrorKind.InvalidInteger, record.LineNumber, column, $"整数として解析できません: '{value}'"));
                failed = true;
                return 0;
            }

            return parsed;
        }

        TEnum OptionalEnum<TEnum>(string column, TEnum fallback)
            where TEnum : struct, Enum
        {
            var value = Raw(column);
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback;
            }

            if (!Enum.TryParse<TEnum>(value.Trim(), ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed))
            {
                errors.Add(new CsvValidationError(
                    CsvValidationErrorKind.InvalidEnumValue,
                    record.LineNumber,
                    column,
                    $"'{value}' は {string.Join(" / ", Enum.GetNames<TEnum>())} のいずれでもありません。"));
                failed = true;
                return fallback;
            }

            return parsed;
        }

        var shortcutPath = Required(CsvFormat.ShortcutPath);
        var targetPath = Required(CsvFormat.TargetPath);
        var shortcutCreatedAt = RequiredDate(CsvFormat.ShortcutCreatedAt);
        var shortcutModifiedAt = RequiredDate(CsvFormat.ShortcutModifiedAt);

        // target_kind は必須列だが、値の妥当性は列挙の検証で見る。
        var rawKind = Raw(CsvFormat.TargetKind);
        if (string.IsNullOrWhiteSpace(rawKind))
        {
            errors.Add(new CsvValidationError(
                CsvValidationErrorKind.MissingRequiredValue, record.LineNumber, CsvFormat.TargetKind, "必須列の値が空です。"));
            failed = true;
        }

        var targetKind = OptionalEnum(CsvFormat.TargetKind, Domain.TargetKind.File);
        var linkState = OptionalEnum(CsvFormat.LinkState, Domain.LinkState.Unknown);
        var linkAccessedAt = OptionalDate(CsvFormat.LinkAccessedAt);

        if (failed)
        {
            return null;
        }

        // 省略された任意列には既定値を当てる。
        var displayName = NonEmptyOr(Raw(CsvFormat.DisplayName), () => TextNormalizer.GetDisplayName(targetPath));
        var extension = targetKind == Domain.TargetKind.Folder
            ? string.Empty
            : NonEmptyOr(Raw(CsvFormat.Extension), () => TextNormalizer.GetExtension(targetPath)).ToLowerInvariant();

        var entry = new RecentEntry
        {
            ShortcutCreatedDate = 0,
            TargetPathKey = string.Empty,
            TargetPath = targetPath,
            DisplayName = displayName,
            DisplayNameKey = string.Empty,
            TargetKind = targetKind,
            Extension = extension,
            ShortcutPath = shortcutPath,
            ShortcutCreatedAt = shortcutCreatedAt,
            ShortcutModifiedAt = shortcutModifiedAt,
            LinkDescription = Raw(CsvFormat.LinkDescription) ?? string.Empty,
            LinkWorkingDirectory = Raw(CsvFormat.LinkWorkingDirectory) ?? string.Empty,
            LinkArguments = Raw(CsvFormat.LinkArguments) ?? string.Empty,
            LinkHotkey = OptionalInt(CsvFormat.LinkHotkey),
            LinkCreatedAt = OptionalDate(CsvFormat.LinkCreatedAt),
            LinkModifiedAt = OptionalDate(CsvFormat.LinkModifiedAt),
            LinkAccessedAt = linkAccessedAt,
            IconSourcePath = NonEmptyOr(Raw(CsvFormat.IconSourcePath), () => targetPath),
            IconIndex = OptionalInt(CsvFormat.IconIndex),
            LastUsedAt = OptionalDate(CsvFormat.LastUsedAt)
                ?? RecentEntryFactory.ResolveLastUsedAt(shortcutModifiedAt, linkAccessedAt, shortcutCreatedAt),
            LastUsedDate = 0,
            LastSyncedAt = OptionalDate(CsvFormat.LastSyncedAt) ?? importedAt,
            LinkState = linkState,
        };

        return failed ? null : RecentEntryFactory.WithDerived(entry);
    }

    private static string NonEmptyOr(string? value, Func<string> fallback) =>
        string.IsNullOrEmpty(value) ? fallback() : value;
}
