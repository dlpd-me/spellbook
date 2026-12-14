using Spellbook.Core.Text;

namespace Spellbook.Core.Domain;

/// <summary>
/// アプリ一覧の 1 レコード（<c>app_entries</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 情報源は AppFolder（Windows の「すべてのアプリ」）。**<c>recent_entries</c> とは別のテーブル**
/// に持つ。一意キーの形が違い、アプリは 1 項目 1 行で日ごとに増えない。
/// </para>
/// <para>
/// **実体の存在確認はしない。**内容は AppFolder の写しで、ファイルシステムへは触らない（要件）。
/// </para>
/// </remarks>
public sealed record AppEntry
{
    /// <summary>DB の行 ID。まだ保存していない項目では 0。</summary>
    public long Id { get; init; }

    /// <summary>
    /// 正規化した解析名。一意キー。
    /// </summary>
    /// <remarks>
    /// 表示名を一意キーにしない。AppFolder には同名の項目が複数現れる（実測で Inno Setup 6 と 7）。
    /// </remarks>
    public required string ParsingKey { get; init; }

    /// <summary>
    /// AppFolder の解析名（原文）。**起動にはこの値を使う。**
    /// </summary>
    /// <remarks>
    /// Win32 なら実体パス、Microsoft Store のアプリなら AppUserModelID になる。
    /// </remarks>
    public required string ParsingName { get; init; }

    public required string DisplayName { get; init; }

    /// <summary>正規化した表示名（絞り込み用）。</summary>
    public required string DisplayNameKey { get; init; }

    /// <summary>
    /// 実体のパス。**持たない項目では空文字**（Microsoft Store のアプリなど）。
    /// </summary>
    /// <remarks>
    /// 空文字と「取得に失敗した」を区別しない。どちらも「パスが無い」として同じ表示になる。
    /// </remarks>
    public string TargetPath { get; init; } = string.Empty;

    /// <summary>
    /// 正規化した実行ファイル名（拡張子なし）。**絞り込みの別名として使う**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 表示名だけでは英字で引けないアプリが多い。実測では 203 件中 98 件が表示名に英字を
    /// 1 文字も含まず、そのうち 94 件は実行ファイル名で引ける
    /// （「タスク マネージャー」→ <c>taskmgr</c>、「メモ帳」→ <c>Notepad</c>）。
    /// </para>
    /// <para>
    /// **AUMID は使わない。**`Microsoft.WindowsNotepad_8wekyb3d8bbwe!App` を部分一致に
    /// 含めると「WindowsNotepad」や「windows」でも当たってしまい、スタートメニューの
    /// 挙動と食い違う。画面には出さず、検索にだけ使う。
    /// </para>
    /// </remarks>
    public string ExeNameKey { get; init; } = string.Empty;

    public string IconSourcePath { get; init; } = string.Empty;

    public int IconIndex { get; init; }

    /// <summary>
    /// Spellbook から起動した回数。並び順の第一キー。
    /// </summary>
    /// <remarks>
    /// **走査では変化しない**。0 に戻るのは「起動回数をリセット」と DB の作り直しだけ。
    /// </remarks>
    public int LaunchCount { get; init; }

    public required DateTimeOffset LastSyncedAt { get; init; }

    /// <summary>一度も起動していないか。表示の出し分けに使う。</summary>
    public bool IsNeverLaunched => LaunchCount == 0;

    /// <summary>実体のパスを持つか。`Ctrl+Enter` を出さない判断には使わない。</summary>
    public bool HasTargetPath => TargetPath.Length > 0;

    /// <summary>
    /// 走査で得た値から、正規化を済ませた項目を作る。
    /// </summary>
    /// <param name="parsingName">AppFolder の解析名。</param>
    /// <param name="displayName">表示名。</param>
    /// <param name="targetPath">実体のパス。持たなければ空文字。</param>
    /// <param name="lastSyncedAt">走査した日時。</param>
    /// <param name="exeName">
    /// 実行ファイル名。拡張子付き・パス付きのどちらでもよく、葉の名前だけを取り出して
    /// 正規化する。取れなければ空文字。
    /// </param>
    public static AppEntry Create(
        string parsingName,
        string displayName,
        string targetPath,
        DateTimeOffset lastSyncedAt,
        string iconSourcePath = "",
        int iconIndex = 0,
        string exeName = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parsingName);
        ArgumentNullException.ThrowIfNull(displayName);
        ArgumentNullException.ThrowIfNull(targetPath);
        ArgumentNullException.ThrowIfNull(exeName);

        return new AppEntry
        {
            ExeNameKey = NormalizeExeName(exeName),
            // 末尾区切りの除去は行わない。解析名はパスとは限らず、AUMID の末尾を削ると
            // 別の値になる。
            ParsingKey = TextNormalizer.Normalize(parsingName),
            ParsingName = parsingName,
            DisplayName = displayName,
            DisplayNameKey = TextNormalizer.Normalize(displayName),
            TargetPath = targetPath,
            IconSourcePath = iconSourcePath.Length > 0 ? iconSourcePath : targetPath,
            IconIndex = iconIndex,
            LastSyncedAt = lastSyncedAt,
        };
    }

    /// <summary>
    /// 実行ファイル名から絞り込み用のキーを作る。
    /// </summary>
    /// <remarks>
    /// 葉の名前だけを取り、拡張子を落として正規化する。<c>Notepad\Notepad.exe</c> は
    /// <c>notepad</c> に、<c>C:\…\chrome.exe</c> は <c>chrome</c> になる。
    /// </remarks>
    public static string NormalizeExeName(string exeName)
    {
        ArgumentNullException.ThrowIfNull(exeName);

        if (exeName.Length == 0)
        {
            return string.Empty;
        }

        var leaf = TextNormalizer.GetDisplayName(exeName);

        var dot = leaf.LastIndexOf('.');
        if (dot > 0)
        {
            leaf = leaf[..dot];
        }

        return TextNormalizer.Normalize(leaf);
    }
}
