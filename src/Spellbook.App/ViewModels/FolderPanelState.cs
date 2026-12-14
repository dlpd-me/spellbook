namespace Spellbook.App.ViewModels;

/// <summary>フォルダパネルの状態。</summary>
public enum FolderPanelStatus
{
    /// <summary>読み込み中。**不定形の進捗と読めた件数を出す**。</summary>
    Loading,

    /// <summary>読み込めた。1 件以上ある。</summary>
    Ready,

    /// <summary>中身が空。「開けない」とは文面を分ける。</summary>
    Empty,

    /// <summary>絞り込みの結果が 0 件。中身はある。</summary>
    NoMatches,

    /// <summary>開けなかった。**理由は画面で区別しない**。</summary>
    Failed,
}

// 行を表す型はここに置かない。
//
// **一覧に出るのは階層の中身だけになった**。以前は「..（親フォルダへ）」という
// 実体を持たない行が混ざっていたため、`FolderEntry` を包む `FolderRow` が要った。
// 「..」を廃止した後は包む理由が無いので、`FolderEntry` をそのまま画面へ渡す。
