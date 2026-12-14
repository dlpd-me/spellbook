using Spellbook.Core.Domain;

namespace Spellbook.Platform.Windows.Apps;

/// <summary>走査の結果。</summary>
/// <param name="Entries">取得できた項目。失敗時は空。</param>
/// <param name="Succeeded">
/// 最後まで取得できたか。**<c>false</c> のときは DB を触ってはいけない**。
/// 途中までの集合で突き合わせると、生きているアプリを巻き添えに削除する。
/// </param>
/// <param name="FailureReason">失敗の理由。ログに出す。成功時は <c>null</c>。</param>
public sealed record AppScanResult(
    IReadOnlyList<AppEntry> Entries,
    bool Succeeded,
    string? FailureReason = null)
{
    public static AppScanResult Success(IReadOnlyList<AppEntry> entries) => new(entries, true);

    public static AppScanResult Failure(string reason) => new([], false, reason);
}

/// <summary>
/// AppFolder（Windows の「すべてのアプリ」）を列挙する抽象（要件「アプリランチャー」）。
/// </summary>
/// <remarks>
/// <para>
/// 実装は Shell の COM に依存するため <c>Spellbook.Platform.Windows</c> に置く。
/// テストは数えるだけの実装を差し込む。
/// </para>
/// <para>
/// **実体の存在確認はしない。**AppFolder が返した値をそのまま写すだけで、
/// 得られたパスが実在するかは確かめない（要件）。
/// </para>
/// </remarks>
public interface IAppFolderScanner
{
    /// <summary>
    /// AppFolder を全件走査する。
    /// </summary>
    /// <param name="progress">
    /// 進捗（取得済み件数, 総数）。総数が分かる前は総数に 0 を渡す。
    /// </param>
    /// <remarks>
    /// 例外を投げず、失敗は <see cref="AppScanResult.Succeeded"/> で返す。
    /// 走査は常駐中の任意のタイミングで走り、投げると呼び出し側が握り潰す形になりやすいため。
    /// </remarks>
    Task<AppScanResult> ScanAsync(
        IProgress<(int Scanned, int Total)>? progress = null,
        CancellationToken cancellationToken = default);
}
