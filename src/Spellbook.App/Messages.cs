using System.Globalization;
using Spellbook.Core.Search;
using Spellbook.Platform.Windows.Shell;

namespace Spellbook.App;

/// <summary>
/// 利用者へ表示するメッセージの一元管理。
/// </summary>
/// <remarks>
/// ID をここに集約し、表示箇所ごとに文字列を散らさない。
/// </remarks>
public static class Messages
{
    // ---- 検索 ----

    /// <summary>検索結果 0 件。</summary>
    public const string NoResults = "該当する項目がありません";

    /// <summary>スラッシュコマンドの構文エラー。種別ごとにヒントを出す。</summary>
    public static string SyntaxHint(ParseErrorKind error) =>
        error switch
        {
            ParseErrorKind.UnknownCommand => CommandList,
            ParseErrorKind.ConflictingKind => "/file、/folder、/type は同時に指定できません",
            ParseErrorKind.DuplicateDate => "/date は 1 つだけ指定できます",
            ParseErrorKind.MissingArgument => "書式: /type {拡張子} {検索語} / /date {YYYYMMDD} {検索語}",
            ParseErrorKind.InvalidDate => "日付は YYYYMMDD 形式で指定します",
            ParseErrorKind.InvalidDateRange => "開始日は終了日以前を指定します",
            ParseErrorKind.InvalidExtension => "拡張子はドットなしで 1 つだけ指定します（例: txt）",
            ParseErrorKind.UnclosedQuote => "引用符が閉じられていません",
            ParseErrorKind.TrailingArgument => "/setting、/recent、/app、/favorites に引数は指定できません",
            _ => CommandList,
        };

    /// <summary>
    /// 利用可能なコマンドの一覧。入力が <c>/</c> のみ、または未知のコマンドのときに出す。
    /// </summary>
    /// <remarks>
    /// **解釈できるコマンドをすべて載せる**。一部だけを載せると、
    /// 載っていないコマンドが無いものとして読まれる。`/recent` を足すまで実際にそうなっていた。
    /// </remarks>
    /// <remarks>
    /// **並べるのは主名だけ**。エイリアスまで並べると 26 個になり、
    /// 1 行のヒントに収まらないうえ、どれが正式名か読めなくなる。
    /// </remarks>
    public const string CommandList =
        "/recent  /app  /favorites  /file  /folder  /type {拡張子}  "
        + "/date {YYYYMMDD[-YYYYMMDD]}  /missing  /all  /reveal  /setting";

    // ---- 開く----

    /// <summary>失敗理由に対応するメッセージを返す。</summary>
    public static string OpenFailure(LaunchFailureReason reason, string displayName, string? detail) =>
        reason switch
        {
            LaunchFailureReason.NotFound => $"対象が見つかりません: {displayName}",
            LaunchFailureReason.AccessDenied => $"アクセスが拒否されました: {displayName}",
            LaunchFailureReason.NetworkUnavailable => $"ネットワーク上の場所にアクセスできません: {displayName}",
            LaunchFailureReason.NoAssociation => "このファイルを開くアプリケーションが関連付けられていません",
            _ => string.IsNullOrEmpty(detail) ? "開けませんでした" : $"開けませんでした: {detail}",
        };

    /// <summary>
    /// 「開く」の結果を待っている。
    /// </summary>
    /// <remarks>
    /// **画面には文字を出さない。**入力欄と一覧のあいだに不定形のバーだけを置き、この文字列は
    /// 読み上げ用の名前として使う。細い帯に文字を入れると一覧の行を押しのけることになる。
    /// </remarks>
    public const string Opening = "開いています";

    // ---- データベース----

    /// <summary>DB の再作成にも失敗した。</summary>
    public static string DatabaseUnavailable(string logPath) =>
        $"データベースを読み込めません。ログ: {logPath}";

    /// <summary>DB のスキーマ版が新しい。</summary>
    public const string ReadOnlyMode = "このバージョンでは読み取り専用で動作します";

    /// <summary>DB 書き込み失敗。同一セッション中 1 回だけ通知する。</summary>
    public const string SyncFailed = "最近使ったファイルの同期に失敗しました";

    /// <summary>DB が破損していたため再作成した。</summary>
    public const string DatabaseRecreated =
        "データベースを作り直しました。最近使ったファイルから再構築しています";

    // ---- 設定----

    /// <summary>ホットキーの登録失敗。</summary>
    public const string HotKeyRegistrationFailed = "他のアプリケーションが同じキーを使用しています";

    /// <summary>ログイン時起動の登録失敗。</summary>
    public const string LaunchAtLoginFailed = "ログイン時起動を設定できませんでした";

    // ---- CSV----

    /// <summary>CSV インポートの検証エラー。</summary>
    public const string ImportRejected = "読み込めませんでした。データベースは変更していません";

    /// <summary>CSV インポート成功。</summary>
    public static string ImportSucceeded(int added, int updated) =>
        string.Create(CultureInfo.CurrentCulture, $"追加 {added} 件、更新 {updated} 件");

    /// <summary>CSV エクスポート失敗。</summary>
    public static string ExportFailed(string reason) => $"書き出しに失敗しました: {reason}";

    /// <summary>CSV エクスポート成功。</summary>
    public static string ExportSucceeded(long count) =>
        string.Create(CultureInfo.CurrentCulture, $"{count} 件を書き出しました");

    /// <summary>設定のバックアップ成功。</summary>
    public static string SettingsBackupSucceeded(string path) => $"設定を書き出しました: {path}";

    /// <summary>設定のバックアップ失敗。</summary>
    public static string SettingsBackupFailed(string reason) => $"設定を書き出せませんでした: {reason}";

    /// <summary>設定の復元成功。</summary>
    public const string SettingsRestoreSucceeded = "設定を復元しました";

    /// <summary>設定の復元失敗（ファイルを読めなかった）。</summary>
    public static string SettingsRestoreFailed(string reason) => $"設定を読み込めませんでした: {reason}";

    /// <summary>
    /// 設定の復元を受け付けなかった（JSON として解釈できない）。
    /// </summary>
    /// <remarks>**「変更していない」と言い切る。**中途半端に当たっていないか気にさせない。</remarks>
    public const string SettingsRestoreRejected = "読み込めませんでした。設定は変更していません";

    // ---- 非表示----

    /// <summary>非表示の指定の追加に失敗。</summary>
    public const string HiddenRuleAddFailure = "非表示にできませんでした";

    /// <summary>非表示の指定の解除に失敗。</summary>
    public const string HiddenRuleRemoveFailure = "非表示を解除できませんでした";

    /// <summary>非表示の指定の読み込みに失敗。</summary>
    public const string HiddenRuleLoadFailure = "非表示の指定を読み込めませんでした";

    // ---- アプリランチャー----

    /// <summary>
    /// アプリ一覧の更新に失敗。
    /// </summary>
    /// <remarks>
    /// **トレイ通知にしない**。ランチャーの画面内にだけ出し、ログへも記録する。
    /// 前回の一覧は残すので、使えない状態にはならない。
    /// </remarks>
    public const string AppScanFailure = "アプリ一覧を更新できませんでした。前回の一覧を表示しています";

    /// <summary>アプリの起動に失敗。</summary>
    public static string AppLaunchFailure(string? detail) =>
        detail is { Length: > 0 } ? $"起動できませんでした: {detail}" : "起動できませんでした";

    /// <summary>起動回数のリセット完了。</summary>
    public const string AppLaunchCountsReset = "起動回数をリセットしました";

    /// <summary>アプリ一覧の絞り込みが 0 件。</summary>
    public const string NoApps = "一致するアプリがありません";

    // ---- お気に入り----

    /// <summary>
    /// お気に入りが 1 件も無い。
    /// </summary>
    /// <remarks>
    /// **絞り込み 0 件（<see cref="NoFavoriteMatches"/>）と分ける**。
    /// 前者は管理画面で登録する、後者は絞り込みを消す、と次の操作が違う。
    /// </remarks>
    public const string NoFavorites = "お気に入りがありません";

    /// <summary>お気に入りの絞り込みが 0 件。登録はある。</summary>
    public const string NoFavoriteMatches = "一致するお気に入りがありません";

    /// <summary>
    /// お気に入りの対象が見つからない。
    /// </summary>
    /// <remarks>
    /// **その場の判定ではない。**前に開こうとして見つからなかった記録を出しているだけで、
    /// 一覧の表示では存在確認をしない（要件の禁止事項）。
    /// </remarks>
    public const string FavoriteMissing = "見つかりません";

    /// <summary>お気に入りの保存に失敗（追加・編集・削除・並び替え）。</summary>
    public const string FavoriteSaveFailure = "保存できませんでした";

    /// <summary>お気に入りの読み込み（CSV）に失敗。**行番号まで添える**。</summary>
    public static string FavoriteImportFailed(string reason) => $"読み込みに失敗しました: {reason}";

    /// <summary>お気に入りの書き出し（CSV）に失敗。</summary>
    public static string FavoriteExportFailed(string reason) => $"書き出しに失敗しました: {reason}";

    /// <summary>お気に入りの読み込み完了。</summary>
    public static string FavoriteImportSucceeded(int count) =>
        string.Create(CultureInfo.CurrentCulture, $"{count} 件を読み込みました");

    /// <summary>お気に入りの書き出し完了。</summary>
    public static string FavoriteExportSucceeded(int count) =>
        string.Create(CultureInfo.CurrentCulture, $"{count} 件を書き出しました");

    /// <summary>お気に入りの読み込みに失敗（管理画面の一覧）。</summary>
    public const string FavoriteLoadFailure = "お気に入りを読み込めませんでした";

    // ---- フォルダパネル----

    /// <summary>
    /// 中身が空。
    /// </summary>
    /// <remarks>
    /// **検索結果 0 件（<see cref="NoResults"/>）と分ける**。同じ「何も無い」でも、
    /// フォルダが空なのと絞り込みに当たらないのとでは次の操作が違う。
    /// </remarks>
    public const string FolderEmpty = "このフォルダは空です";

    /// <summary>
    /// フォルダを開けない。
    /// </summary>
    /// <remarks>
    /// **理由（不在・権限・切断）で文面を変えない**（要件）。区別はログへ記録する。
    /// 理由が分かってもこの画面からできることは変わらない。
    /// </remarks>
    public const string FolderUnavailable = "このフォルダを開けませんでした";

    /// <summary>フォルダパネルの絞り込みが 0 件。</summary>
    public const string NoFolderMatches = "一致する項目がありません";

    /// <summary>
    /// いまの階層のパスをコピーした。
    /// </summary>
    /// <remarks>
    /// **成功でも出す。**クリップボードは見えないので、何も出さないと押せたかどうか
    /// 確かめる手段が無い。出す場所はフッターの左で、**3 秒で件数へ戻す。**
    /// </remarks>
    public const string FolderPathCopied = "パスをコピーしました";

    /// <summary>
    /// パスをコピーできなかった。
    /// </summary>
    /// <remarks>
    /// **理由を文面に入れない**。他のアプリがクリップボードを掴んでいるのが主な原因で、
    /// 利用者にできるのは押し直すことだけ。理由はログへ残す。
    /// </remarks>
    public const string FolderPathCopyFailed = "パスをコピーできませんでした";

    /// <summary>
    /// この階層の件数。フッターの左に出す。
    /// </summary>
    /// <remarks>隠し指定で外した項目は数えない。画面に出ていないものを数えても意味がない。</remarks>
    public static string FolderCount(int count) =>
        string.Create(CultureInfo.CurrentCulture, $"{count} 件");

    /// <summary>
    /// 読み込み中の表示。
    /// </summary>
    /// <remarks>
    /// **割合を出さない。**総数は事前に分からず、先に数えると待ち時間が 2 倍になる。
    /// 読めた件数だけを増やしていく。
    /// </remarks>
    public static string FolderLoading(int loaded) =>
        string.Create(CultureInfo.CurrentCulture, $"読み込んでいます… {loaded} 件");

    /// <summary>走査中の進捗。</summary>
    /// <param name="isFirstScan">
    /// 一度も完了していない走査か。初回は「作成」、以降は「更新」と書き分ける。
    /// </param>
    public static string AppScanProgress(int scanned, int total, bool isFirstScan)
    {
        var counts = string.Create(CultureInfo.CurrentCulture, $"（{scanned} / {total}）");

        return isFirstScan
            ? "アプリ一覧を作成しています…" + counts
            : "アプリ一覧を更新しています…" + counts;
    }
}
