using Spellbook.Core.Folders;

namespace Spellbook.Platform.Windows.Folders;

/// <summary>フォルダの列挙に失敗した理由。**画面では区別しない**。</summary>
/// <remarks>
/// 区別はログにだけ残す。理由が分かっても
/// この画面からできること（作成も権限変更もしない）は変わらない。
/// </remarks>
public enum FolderFailureReason
{
    None = 0,

    /// <summary>場所が無い。</summary>
    NotFound,

    /// <summary>権限が無い。</summary>
    AccessDenied,

    /// <summary>ネットワーク上の場所へ届かない。</summary>
    NetworkUnavailable,

    /// <summary>その他。</summary>
    Failed,
}

/// <summary>
/// 1 階層の列挙の結果。
/// </summary>
/// <remarks>
/// **中止したときは <see cref="Entries"/> を返さない。**途中までの配列は並べ替えが済んでおらず、
/// 欠けていることも画面から読めない。呼び出し側は中止前の階層のまま留まる。
/// </remarks>
public sealed record FolderEnumerationResult
{
    private FolderEnumerationResult(
        bool succeeded, IReadOnlyList<FolderEntry> entries, FolderFailureReason reason)
    {
        Succeeded = succeeded;
        Entries = entries;
        Reason = reason;
    }

    public bool Succeeded { get; }

    /// <summary>列挙できた項目。失敗したときは空。並び順は問わない（並べ替えは Core が行う）。</summary>
    public IReadOnlyList<FolderEntry> Entries { get; }

    public FolderFailureReason Reason { get; }

    public static FolderEnumerationResult Success(IReadOnlyList<FolderEntry> entries) =>
        new(true, entries, FolderFailureReason.None);

    public static FolderEnumerationResult Failure(FolderFailureReason reason) =>
        new(false, [], reason);
}

/// <summary>
/// 1 階層を列挙する。テストで差し替える。
/// </summary>
/// <remarks>
/// **再帰的にはたどらない。**渡された階層の直下だけを返す。
/// </remarks>
public interface IFolderEnumerator
{
    /// <param name="path">列挙する階層。</param>
    /// <param name="progress">
    /// 読めた件数の通知。**総数は渡さない。**先に数えると待ち時間が 2 倍になる。
    /// </param>
    Task<FolderEnumerationResult> EnumerateAsync(
        string path,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default);
}
