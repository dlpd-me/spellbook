namespace Spellbook.Core.Domain;

/// <summary>
/// <c>recent_entries</c> の 1 レコードに対応する不変レコード。
/// </summary>
/// <remarks>
/// 列の接頭辞は情報源を表す。
/// <list type="bullet">
///   <item><description><c>Shortcut*</c> … <c>.lnk</c> ファイル自身のファイルシステム属性</description></item>
///   <item><description><c>Link*</c> … <c>.lnk</c> の内部データ（ヘッダおよび StringData）</description></item>
///   <item><description><c>Target*</c> … 対象パスから文字列として導出した値</description></item>
/// </list>
/// 対象ファイル本体へアクセスして得る値は 1 つも持たない。
/// </remarks>
public sealed record RecentEntry
{
    /// <summary>一意キーの前半。<c>.lnk</c> 自身の作成日（ローカル、<c>YYYYMMDD</c>）。</summary>
    public required int ShortcutCreatedDate { get; init; }

    /// <summary>一意キーの後半。正規化した対象パス。</summary>
    public required string TargetPathKey { get; init; }

    /// <summary>対象パス（原文のまま）。</summary>
    public required string TargetPath { get; init; }

    /// <summary>ファイル名またはフォルダ名。</summary>
    public required string DisplayName { get; init; }

    /// <summary>正規化した表示名（検索用）。</summary>
    public required string DisplayNameKey { get; init; }

    public required TargetKind TargetKind { get; init; }

    /// <summary>小文字・ドットなし。フォルダは空文字。</summary>
    public string Extension { get; init; } = string.Empty;

    /// <summary><c>.lnk</c> のフルパス。</summary>
    public required string ShortcutPath { get; init; }

    /// <summary><c>.lnk</c> 自身の作成日時。<see cref="ShortcutCreatedDate"/> の元になるため更新しない。</summary>
    public required DateTimeOffset ShortcutCreatedAt { get; init; }

    /// <summary><c>.lnk</c> 自身の更新日時。<see cref="LastUsedAt"/> の第一候補。</summary>
    public required DateTimeOffset ShortcutModifiedAt { get; init; }

    /// <summary>StringData の <c>NAME_STRING</c>（コメント）。</summary>
    public string LinkDescription { get; init; } = string.Empty;

    /// <summary>StringData の <c>WORKING_DIR</c>。</summary>
    public string LinkWorkingDirectory { get; init; } = string.Empty;

    /// <summary>StringData の <c>COMMAND_LINE_ARGUMENTS</c>。</summary>
    public string LinkArguments { get; init; } = string.Empty;

    /// <summary>ヘッダの <c>HotKey</c>（16 bit 生値、0 = なし）。</summary>
    public int LinkHotkey { get; init; }

    /// <summary>ヘッダ <c>CreationTime</c>。対象のスナップショット。0 のときは <c>null</c>。</summary>
    public DateTimeOffset? LinkCreatedAt { get; init; }

    /// <summary>ヘッダ <c>WriteTime</c>。同上。</summary>
    public DateTimeOffset? LinkModifiedAt { get; init; }

    /// <summary>ヘッダ <c>AccessTime</c>。同上。並び順には使わない。</summary>
    public DateTimeOffset? LinkAccessedAt { get; init; }

    /// <summary>アイコン取得元パス。<c>ICON_LOCATION</c> がなければ <see cref="TargetPath"/>。</summary>
    public string IconSourcePath { get; init; } = string.Empty;

    public int IconIndex { get; init; }

    /// <summary>最終使用日時。並び順と <c>/d</c> の唯一の基準。</summary>
    public required DateTimeOffset LastUsedAt { get; init; }

    /// <summary><see cref="LastUsedAt"/> のローカル日付（<c>YYYYMMDD</c>）。</summary>
    public required int LastUsedDate { get; init; }

    public required DateTimeOffset LastSyncedAt { get; init; }

    public LinkState LinkState { get; init; } = LinkState.Unknown;
}
