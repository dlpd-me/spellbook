using Spellbook.Core.Domain;
using Spellbook.Core.Search;

namespace Spellbook.Core.Repositories;

/// <summary>
/// <c>recent_entries</c> への操作の抽象。SQLite 実装は <c>Spellbook.Data</c> に置く。
/// </summary>
/// <remarks>
/// この抽象はファイルシステムへ触れない。DB に保持しているパスの存在確認は「開く」対象 1 件に限られ、
/// その判定は <c>Spellbook.Platform.Windows</c> の責務（要件の禁止事項）。
/// </remarks>
public interface IRecentEntryRepository
{
    /// <summary>
    /// 条件に合うレコードを対象パス単位に集約して返す。
    /// </summary>
    /// <param name="query">解析済みの検索条件。</param>
    /// <param name="cursor">直前ページ末尾の位置。先頭ページなら <c>null</c>。</param>
    /// <param name="limit">取得件数。初回は 10、以降は 20。</param>
    Task<IReadOnlyList<SearchResultItem>> SearchAsync(
        SearchQuery query,
        SearchCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// upsert 文で反映する。競合時は新しい情報で上書きしつつ <c>link_state</c> を保持する。
    /// </summary>
    /// <remarks>全件走査では 500 件ごとに 1 トランザクションでまとめる。</remarks>
    Task<int> UpsertAsync(IReadOnlyList<RecentEntry> entries, CancellationToken cancellationToken = default);

    /// <summary>
    /// CSV エクスポート用の全件列挙。<c>last_used_at</c> 降順、同値は <c>target_path</c> 昇順。
    /// </summary>
    IAsyncEnumerable<RecentEntry> EnumerateAllAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 突合キーで 1 件取得する。CSV インポートのマージに使う。
    /// </summary>
    Task<RecentEntry?> FindAsync(
        int shortcutCreatedDate,
        string targetPathKey,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 「開く」操作の結果で <c>link_state</c> を更新する。
    /// </summary>
    /// <remarks>
    /// 同じ対象パスを指すレコードすべてを更新する。書き込みは同期キューを通し、結果は待たない。
    /// </remarks>
    Task UpdateLinkStateAsync(
        string targetPathKey,
        LinkState state,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 詳細パネルが出す 1 対象分をまとめて取る。
    /// </summary>
    /// <param name="targetPathKey">正規化した対象パス。一覧の 1 行が持つ集約キー。</param>
    /// <returns>該当が 1 件も無ければ <c>null</c>。</returns>
    /// <remarks>
    /// 同じ対象パスを指すレコードは新しい順に <see cref="TargetDetail.ShortcutLimit"/> 件まで返し、
    /// 総数と最古の使用日時を添える。**ここでも存在確認はしない。**
    /// 確認は呼び出し側が 1 件だけ行う。
    /// </remarks>
    Task<TargetDetail?> GetDetailAsync(string targetPathKey, CancellationToken cancellationToken = default);
    /// <summary>レコード総数。CSV エクスポートの進捗表示に使う。</summary>
    Task<long> CountAsync(CancellationToken cancellationToken = default);
}
