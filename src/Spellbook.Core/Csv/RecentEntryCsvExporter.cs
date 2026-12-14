using System.Globalization;
using System.Text;
using Spellbook.Core.Domain;
using Spellbook.Core.Time;

namespace Spellbook.Core.Csv;

/// <summary>
/// <see cref="RecentEntry"/> を CSV の行へ変換する。
/// </summary>
/// <remarks>
/// ファイルへの書き出しは呼び出し側の責務。Core はファイルシステムへ触れない。
/// エクスポートは BOM 付き UTF-8・CRLF で書くこと。
/// </remarks>
public static class RecentEntryCsvExporter
{
    /// <summary>ヘッダ行（末尾に CRLF を含む）。</summary>
    public static string WriteHeader() => CsvTextWriter.WriteRecord(CsvFormat.Columns);

    /// <summary>1 レコードを CSV の 1 行にする（末尾に CRLF を含む）。</summary>
    public static string WriteRow(RecentEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return CsvTextWriter.WriteRecord(ToFields(entry));
    }

    /// <summary>列順（<see cref="CsvFormat.Columns"/>）に並べた値。</summary>
    public static IReadOnlyList<string> ToFields(RecentEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return
        [
            entry.ShortcutPath,
            entry.TargetPath,
            entry.DisplayName,
            entry.TargetKind.ToString(),
            entry.Extension,
            Timestamps.Format(entry.ShortcutCreatedAt),
            Timestamps.Format(entry.ShortcutModifiedAt),
            entry.LinkDescription,
            entry.LinkWorkingDirectory,
            entry.LinkArguments,
            entry.LinkHotkey.ToString(CultureInfo.InvariantCulture),
            FormatOptional(entry.LinkCreatedAt),
            FormatOptional(entry.LinkModifiedAt),
            FormatOptional(entry.LinkAccessedAt),
            entry.IconSourcePath,
            entry.IconIndex.ToString(CultureInfo.InvariantCulture),
            Timestamps.Format(entry.LastUsedAt),
            Timestamps.Format(entry.LastSyncedAt),
            entry.LinkState.ToString(),
        ];
    }

    /// <summary>エクスポートの並び順。<c>last_used_at</c> 降順、同値は <c>target_path</c> 昇順。</summary>
    public static IOrderedEnumerable<RecentEntry> Sort(IEnumerable<RecentEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        return entries
            .OrderByDescending(e => e.LastUsedAt)
            .ThenBy(e => e.TargetPath, StringComparer.Ordinal);
    }

    /// <summary>BOM 付き UTF-8。Excel で開いた際の文字化けを避けるため。</summary>
    public static Encoding Encoding { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    private static string FormatOptional(DateTimeOffset? value) =>
        value is null ? string.Empty : Timestamps.Format(value.Value);
}
