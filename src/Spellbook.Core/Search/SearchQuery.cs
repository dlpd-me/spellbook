namespace Spellbook.Core.Search;

/// <summary>種別による絞り込み。</summary>
public enum TargetKindFilter
{
    Any = 0,
    FileOnly = 1,
    FolderOnly = 2,
}

/// <summary>
/// 検索語 1 つ。
/// </summary>
/// <param name="Pattern">
/// <c>LIKE</c> パターン。前後を <c>%</c> で挟み、ワイルドカードの変換まで済ませてある。
/// </param>
/// <param name="IsExcluded">
/// 除外条件か。<c>true</c> の語は <c>NOT (…)</c> で当てる。
/// </param>
public sealed record SearchTerm(string Pattern, bool IsExcluded = false);

/// <summary>
/// 検索語を当てる先。
/// </summary>
/// <remarks>
/// 設定「ファイル名だけではなくフルパスも検索対象にする」で
/// 切り替える。**検索語の当て先だけ**を変えるもので、種別・拡張子・日付・存在状態の絞り込みには
/// 影響しない。
/// </remarks>
public enum TermTarget
{
    /// <summary>表示名と対象パスの両方。既定。要件の「ファイル名と対象パスを対象とする」。</summary>
    NameAndPath = 0,

    /// <summary>表示名だけ。</summary>
    NameOnly = 1,
}

/// <summary>
/// リンク先の存在状態による絞り込み。
/// </summary>
/// <remarks>
/// <c>Missing</c> の行は既定で表示・検索の対象外にする。両方を同時に見る手段は設けない。
/// </remarks>
public enum LinkStateFilter
{
    /// <summary><c>Missing</c> を除く。既定。</summary>
    ExcludeMissing = 0,

    /// <summary><c>Missing</c> だけを対象にする（<c>/missing</c>）。</summary>
    MissingOnly = 1,
}

/// <summary>
/// 非表示による絞り込み。
/// </summary>
/// <remarks>
/// 存在状態（<see cref="LinkStateFilter"/>）とは**独立した軸**として扱う。「隠した」と「もう無い」は
/// 別のことなので、<c>/reveal</c> と <c>/missing</c> は併用できる。
/// </remarks>
public enum VisibilityFilter
{
    /// <summary>非表示の指定に該当しないものだけ。既定。</summary>
    VisibleOnly = 0,

    /// <summary>指定を無視して両方を対象にする（<c>/all</c>）。</summary>
    All = 1,

    /// <summary>指定に該当するものだけを対象にする（<c>/reveal</c>）。</summary>
    HiddenOnly = 2,
}

/// <summary>
/// 解析済みの検索条件。
/// </summary>
/// <param name="Kind">種別の絞り込み。</param>
/// <param name="Extension">小文字・ドットなしの拡張子。指定がなければ <c>null</c>。</param>
/// <param name="AccessedFrom">日付範囲の開始（両端を含む）。</param>
/// <param name="AccessedTo">日付範囲の終了（両端を含む）。</param>
/// <param name="Terms">
/// 正規化済みの検索語。互いに AND で結合する。除外語は <c>NOT</c> で当てる。
/// </param>
/// <param name="LinkState">
/// 存在状態の絞り込み。既定は <see cref="LinkStateFilter.ExcludeMissing"/>。
/// </param>
/// <param name="Target">
/// 検索語の当て先。既定は <see cref="TermTarget.NameAndPath"/>。
/// </param>
/// <param name="Visibility">
/// 非表示の絞り込み。既定は <see cref="VisibilityFilter.VisibleOnly"/>。
/// </param>
public sealed record SearchQuery(
    TargetKindFilter Kind,
    string? Extension,
    DateOnly? AccessedFrom,
    DateOnly? AccessedTo,
    IReadOnlyList<SearchTerm> Terms,
    LinkStateFilter LinkState = LinkStateFilter.ExcludeMissing,
    TermTarget Target = TermTarget.NameAndPath,
    VisibilityFilter Visibility = VisibilityFilter.VisibleOnly)
{
    /// <summary>検索語もコマンドもない初期表示の条件。</summary>
    /// <remarks>
    /// <c>Missing</c> と非表示の除外は初期表示にも適用される。
    /// </remarks>
    public static SearchQuery Empty { get; } =
        new(TargetKindFilter.Any, null, null, null, []);
}
