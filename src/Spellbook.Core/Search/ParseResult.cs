using System.Diagnostics.CodeAnalysis;

namespace Spellbook.Core.Search;

/// <summary>構文エラーの種類。</summary>
public enum ParseErrorKind
{
    None = 0,

    /// <summary>未知のコマンド名。入力が <c>/</c> のみの場合を含む。</summary>
    UnknownCommand,

    /// <summary><c>/file</c> <c>/folder</c> <c>/type</c> の併用。</summary>
    ConflictingKind,

    /// <summary><c>/d</c> が 2 つ以上。</summary>
    DuplicateDate,

    /// <summary><c>/type</c> または <c>/d</c> に引数がない。</summary>
    MissingArgument,

    /// <summary>8 桁でない、または暦上存在しない日付。</summary>
    InvalidDate,

    /// <summary>開始日 &gt; 終了日。</summary>
    InvalidDateRange,

    /// <summary>先頭が <c>.</c>、空白を含む、複数指定。</summary>
    InvalidExtension,

    /// <summary>閉じられていない <c>"</c>。</summary>
    UnclosedQuote,

    /// <summary><c>/setting</c> に引数がある。</summary>
    TrailingArgument,

    /// <summary><c>/all</c> と <c>/reveal</c> の併用。</summary>
    ConflictingVisibility,
}

/// <summary>解析の結果の種別。</summary>
public enum ParseOutcome
{
    /// <summary>検索を実行する。</summary>
    Search,

    /// <summary>検索を実行せず設定画面を開く（<c>/setting</c>）。</summary>
    OpenSettings,

    /// <summary>
    /// 検索を実行せずアプリランチャーへ切り替える（<c>//</c>）。
    /// </summary>
    /// <remarks>
    /// 切り替えは情報源そのものの変更で、<see cref="SearchQuery"/> の値としては表さない。
    /// </remarks>
    OpenLauncher,

    /// <summary>
    /// 検索を実行せずお気に入りへ切り替える（<c>/favorites</c>）。
    /// </summary>
    /// <remarks>扱いは <see cref="OpenLauncher"/> と同じ。情報源そのものの変更。</remarks>
    OpenFavorites,

    /// <summary>
    /// 検索を実行せず Recent Files の一覧へ切り替える（<c>/recent</c>）。
    /// </summary>
    /// <remarks>
    /// 扱いは <see cref="OpenLauncher"/> と同じ。**既定モードが Recent Files 以外のとき、
    /// Recent Files へ入る手段はこれだけ**（<c>Esc</c> は既定モードへ戻るため）。
    /// </remarks>
    OpenRecent,

    /// <summary>構文エラー。検索は実行せず、直前の結果を表示したままにする。</summary>
    Error,
}

/// <summary>
/// <see cref="SlashCommandParser"/> の結果。パーサは例外を投げずこの型で返す。
/// </summary>
public sealed record ParseResult
{
    private ParseResult(ParseOutcome outcome, SearchQuery? query, ParseErrorKind error, int errorPosition)
    {
        Outcome = outcome;
        Query = query;
        Error = error;
        ErrorPosition = errorPosition;
    }

    public ParseOutcome Outcome { get; }

    public SearchQuery? Query { get; }

    public ParseErrorKind Error { get; }

    /// <summary>入力文字列上のエラー位置（0 起点）。位置を特定できない場合は 0。</summary>
    public int ErrorPosition { get; }

    [MemberNotNullWhen(true, nameof(Query))]
    public bool IsSearch => Outcome == ParseOutcome.Search;

    public static ParseResult Search(SearchQuery query) =>
        new(ParseOutcome.Search, query, ParseErrorKind.None, 0);

    public static ParseResult OpenSettings() =>
        new(ParseOutcome.OpenSettings, null, ParseErrorKind.None, 0);

    public static ParseResult OpenLauncher() =>
        new(ParseOutcome.OpenLauncher, null, ParseErrorKind.None, 0);

    public static ParseResult OpenFavorites() =>
        new(ParseOutcome.OpenFavorites, null, ParseErrorKind.None, 0);

    public static ParseResult OpenRecent() =>
        new(ParseOutcome.OpenRecent, null, ParseErrorKind.None, 0);

    public static ParseResult Failure(ParseErrorKind error, int position) =>
        new(ParseOutcome.Error, null, error, position);
}
