using System.Collections.Immutable;

namespace Spellbook.Core.Csv;

/// <summary>
/// CSV の列定義。列順はエクスポート時の出力順。
/// </summary>
/// <remarks>
/// <c>id</c> / <c>target_path_key</c> / <c>display_name_key</c> / <c>shortcut_created_date</c> /
/// <c>last_used_date</c> は出力しない。内部識別子および派生値で、インポート時に再計算するため。
/// </remarks>
public static class CsvFormat
{
    public const string ShortcutPath = "shortcut_path";
    public const string TargetPath = "target_path";
    public const string DisplayName = "display_name";
    public const string TargetKind = "target_kind";
    public const string Extension = "extension";
    public const string ShortcutCreatedAt = "shortcut_created_at";
    public const string ShortcutModifiedAt = "shortcut_modified_at";
    public const string LinkDescription = "link_description";
    public const string LinkWorkingDirectory = "link_working_directory";
    public const string LinkArguments = "link_arguments";
    public const string LinkHotkey = "link_hotkey";
    public const string LinkCreatedAt = "link_created_at";
    public const string LinkModifiedAt = "link_modified_at";
    public const string LinkAccessedAt = "link_accessed_at";
    public const string IconSourcePath = "icon_source_path";
    public const string IconIndex = "icon_index";
    public const string LastUsedAt = "last_used_at";
    public const string LastSyncedAt = "last_synced_at";
    public const string LinkState = "link_state";

    /// <summary>エクスポートの出力順。19 列。</summary>
    public static ImmutableArray<string> Columns { get; } =
    [
        ShortcutPath,
        TargetPath,
        DisplayName,
        TargetKind,
        Extension,
        ShortcutCreatedAt,
        ShortcutModifiedAt,
        LinkDescription,
        LinkWorkingDirectory,
        LinkArguments,
        LinkHotkey,
        LinkCreatedAt,
        LinkModifiedAt,
        LinkAccessedAt,
        IconSourcePath,
        IconIndex,
        LastUsedAt,
        LastSyncedAt,
        LinkState,
    ];

    /// <summary>1 つでも欠けているとファイル全体をエラーにする列。</summary>
    public static ImmutableHashSet<string> RequiredColumns { get; } =
    [
        ShortcutPath,
        TargetPath,
        TargetKind,
        ShortcutCreatedAt,
        ShortcutModifiedAt,
    ];

    /// <summary>行数の上限。</summary>
    public const int MaxRows = 100_000;

    /// <summary>収集するエラーの上限。</summary>
    public const int MaxErrors = 100;

    /// <summary>既定のエクスポートファイル名を組み立てる。</summary>
    public static string BuildDefaultFileName(DateTimeOffset now) =>
        $"spellbook-export-{now:yyyyMMdd-HHmmss}.csv";
}
