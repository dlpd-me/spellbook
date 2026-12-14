using Spellbook.Core.Domain;

namespace Spellbook.Core.Repositories;

/// <summary>
/// お気に入り（<c>favorites</c>）への操作の抽象（要件「お気に入り」）。
/// </summary>
/// <remarks>
/// <para>
/// **この抽象もファイルシステムへ触れない。**登録・編集の時点で対象が実在するかは
/// 確かめない（要件）。まだ無い場所を先回りして登録できる必要があり、非表示の指定
/// （<see cref="IHiddenRuleRepository"/>）と同じ扱いにしてある。
/// </para>
/// <para>
/// **一意キーは <see cref="FavoriteEntry.Id"/> だけ。**同じ対象パスを表示名違いで
/// 何件でも登録できる。
/// </para>
/// </remarks>
public interface IFavoriteRepository
{
    /// <summary>
    /// 全件を並び順で返す。
    /// </summary>
    /// <remarks>
    /// **絞り込みは呼び出し側がメモリ上で行う**。全件をメモリに載せる規模で、
    /// 並びも利用者の指定なので、絞り込みのたびに問い合わせる理由が無い。
    /// </remarks>
    Task<IReadOnlyList<FavoriteEntry>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>登録の総数。設定画面の件数表示に使う。</summary>
    Task<long> CountAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 1 件足す。**並びの末尾に置く。**
    /// </summary>
    /// <returns>採番された <c>id</c> を持つ 1 件。</returns>
    Task<FavoriteEntry> AddAsync(FavoriteEntry entry, CancellationToken cancellationToken = default);

    /// <summary>
    /// 1 件を書き換える。<see cref="FavoriteEntry.SortOrder"/> は変えない。
    /// </summary>
    /// <returns>書き換えたか。<c>id</c> が見つからなければ <c>false</c>。</returns>
    Task<bool> UpdateAsync(FavoriteEntry entry, CancellationToken cancellationToken = default);

    /// <summary>1 件消す。</summary>
    /// <returns>消したか。</returns>
    Task<bool> RemoveAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 1 件を 1 つ上（<paramref name="delta"/> が負）／下へ動かす。
    /// </summary>
    /// <returns>動いたか。端にいれば <c>false</c>。</returns>
    /// <remarks>
    /// **隣と <c>sort_order</c> を入れ替える。**全件を振り直さないので、値の連続性は
    /// 保証されない。
    /// </remarks>
    Task<bool> MoveAsync(long id, int delta, CancellationToken cancellationToken = default);

    /// <summary>
    /// 「見つからなかった」記録を書き換える。
    /// </summary>
    /// <remarks>
    /// **呼ぶのは開く操作の結果からだけ。**一覧の表示では呼ばない（要件の禁止事項）。
    /// 開けたら <c>false</c> で消す。
    /// </remarks>
    Task SetMissingAsync(long id, bool isMissing, CancellationToken cancellationToken = default);

    /// <summary>
    /// 全件を置き換える（CSV の読み込み）。
    /// </summary>
    /// <remarks>
    /// **1 トランザクションで入れ替える。**解析に失敗したら呼ばないので、
    /// ここへ来た時点で全件が揃っている（要件）。並びは渡された順にする。
    /// </remarks>
    Task ReplaceAllAsync(
        IReadOnlyList<FavoriteEntry> entries,
        CancellationToken cancellationToken = default);
}
