namespace Spellbook.Platform.Windows.Shell;

/// <summary>「開く」に失敗した理由。</summary>
public enum LaunchFailureReason
{
    None = 0,

    /// <summary>存在確認に失敗した。「対象が見つかりません」。</summary>
    NotFound,

    /// <summary><see cref="UnauthorizedAccessException"/>。「アクセスが拒否されました」。</summary>
    AccessDenied,

    /// <summary>UNC パスで到達不可・タイムアウト。</summary>
    NetworkUnavailable,

    /// <summary>関連付けなし（<c>Win32Exception</c> 1155 等）。</summary>
    NoAssociation,

    /// <summary>その他の起動失敗。</summary>
    LaunchFailed,
}

/// <summary>
/// Platform 層の操作結果。例外を投げず、この型で返す。
/// </summary>
public sealed record OperationResult
{
    private OperationResult(bool succeeded, LaunchFailureReason reason, string? detail)
    {
        Succeeded = succeeded;
        Reason = reason;
        Detail = detail;
    }

    public bool Succeeded { get; }

    public LaunchFailureReason Reason { get; }

    /// <summary>システムのメッセージなど、画面に添える補足。</summary>
    public string? Detail { get; }

    public static OperationResult Success() => new(true, LaunchFailureReason.None, null);

    public static OperationResult Failure(LaunchFailureReason reason, string? detail = null) =>
        new(false, reason, detail);
}
