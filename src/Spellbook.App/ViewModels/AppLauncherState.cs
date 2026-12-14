namespace Spellbook.App.ViewModels;

/// <summary>アプリ一覧の走査の状態。</summary>
public enum AppScanStatus
{
    /// <summary>走っていない。</summary>
    Idle,

    /// <summary>走査中。一覧は前回の内容を出したままにする。</summary>
    Scanning,

    /// <summary>
    /// 失敗した。**前回の内容は消さない**。画面内に理由を出し、ログにも残す。
    /// </summary>
    Failed,
}

/// <summary>
/// <c>Esc</c> を 1 段処理した結果。
/// </summary>
public enum EscapeAction
{
    /// <summary>詳細パネルを閉じた。</summary>
    ClosedDetail,

    /// <summary>検索キーワードを消した（設定が有効なときだけ）。</summary>
    ClearedSearchText,

    /// <summary>フォルダパネルを閉じた（読み込み中だった場合は中止した）。</summary>
    ClosedFolderPanel,

    // **モードを抜ける値は無い**。`Esc` は開いているものを
    // 閉じるだけで、モードは動かさない。モードが既定へ戻るのは次の再表示。

    /// <summary>閉じるものが無かった。呼び出し側がウィンドウを閉じる。</summary>
    CloseWindow,
}
