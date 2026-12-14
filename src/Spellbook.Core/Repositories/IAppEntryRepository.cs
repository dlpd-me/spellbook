using Spellbook.Core.Domain;

namespace Spellbook.Core.Repositories;

/// <summary>
/// アプリ一覧（<c>app_entries</c>）への操作の抽象。
/// </summary>
/// <remarks>
/// この抽象もファイルシステムへ触れない。AppFolder の列挙は
/// <c>Spellbook.Platform.Windows</c> の責務で、ここは受け取った項目を保存するだけ。
/// </remarks>
public interface IAppEntryRepository
{
    /// <summary>
    /// 表示名で絞り込んで一覧を返す。
    /// </summary>
    /// <param name="filter">
    /// 表示名の部分一致。<c>null</c> または空なら全件。大文字小文字は区別しない。
    /// </param>
    /// <param name="limit">取得件数。</param>
    /// <remarks>
    /// <para>
    /// 並びは <c>launch_count</c> の降順、同数は表示名の昇順（要件）。
    /// 一度も起動していない項目は回数のあるものの後ろに来る。
    /// </para>
    /// <para>
    /// **ワイルドカードと除外は解釈しない**。<c>*</c> <c>?</c> <c>-</c> は文字として当てる。
    /// </para>
    /// </remarks>
    Task<IReadOnlyList<AppEntry>> SearchAsync(
        string? filter = null,
        int limit = 100,
        CancellationToken cancellationToken = default);

    /// <summary>登録されている項目数。設定画面の件数表示に使う。</summary>
    Task<long> CountAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 走査の結果でテーブルを更新する。
    /// </summary>
    /// <param name="entries">走査で得た項目すべて。</param>
    /// <returns>追加・更新・削除した件数。</returns>
    /// <remarks>
    /// <para>
    /// **テーブルを消して作り直すのではなく、渡された集合へ突き合わせる。**
    /// </para>
    /// <list type="bullet">
    ///   <item><description>既にある項目 … 表示名・パス・アイコン・同期日時を更新する。
    ///     <c>LaunchCount</c> は**触らない**</description></item>
    ///   <item><description>新しく現れた項目 … 追加する（<c>LaunchCount</c> は 0）</description></item>
    ///   <item><description>集合に無い項目 … 削除する（アンインストール済み）</description></item>
    /// </list>
    /// <para>
    /// 呼び出し側は**走査が最後まで成功したときだけ**これを呼ぶこと。途中で失敗した集合を渡すと、
    /// 生きているアプリを巻き添えに削除する。
    /// </para>
    /// </remarks>
    Task<AppSyncResult> ReplaceAllAsync(
        IReadOnlyList<AppEntry> entries,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 起動に成功した項目の回数を 1 つ増やす。
    /// </summary>
    /// <param name="parsingKey">正規化した解析名。</param>
    /// <returns>増やせたか。該当が無ければ <c>false</c>。</returns>
    Task<bool> IncrementLaunchCountAsync(
        string parsingKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// すべての項目の起動回数を 0 に戻す（設定画面）。
    /// </summary>
    /// <returns>戻した件数。</returns>
    /// <remarks>行そのものは消さない。消すのは走査の役目。</remarks>
    Task<int> ResetLaunchCountsAsync(CancellationToken cancellationToken = default);

    /// <summary>最後に走査した日時。一度も走査していなければ <c>null</c>。</summary>
    Task<DateTimeOffset?> GetLastSyncedAtAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// <see cref="IAppEntryRepository.ReplaceAllAsync"/> の結果。
/// </summary>
/// <param name="Added">新しく追加した件数。</param>
/// <param name="Updated">既存を更新した件数。</param>
/// <param name="Removed">AppFolder から消えて削除した件数。</param>
public readonly record struct AppSyncResult(int Added, int Updated, int Removed)
{
    public int Total => Added + Updated;
}
