namespace Spellbook.App.ViewModels;

/// <summary>メイン画面の表示状態。</summary>
public enum MainViewStatus
{
    /// <summary>初期表示。最終使用日時の降順で最大 10 件。状態表示なし。</summary>
    Initial,

    /// <summary>検索中。前回結果を保持する。</summary>
    Searching,

    /// <summary>検索結果あり。</summary>
    Results,

    /// <summary>0 件。「該当する項目がありません」。</summary>
    Empty,

    /// <summary>構文エラー。前回結果を保持し、ヒント領域に使用方法を出す。</summary>
    SyntaxError,

    /// <summary>「開く」に失敗した。結果と選択を保持し、失敗理由を出す。</summary>
    OpenFailed,

    /// <summary>DB エラー。一覧は空。</summary>
    DatabaseError,
}
