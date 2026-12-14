using Spellbook.Core.Domain;

namespace Spellbook.Core.Repositories;

/// <summary>
/// 非表示の指定（<c>hidden_rules</c>）への操作の抽象。
/// </summary>
/// <remarks>
/// <para>
/// **この抽象もファイルシステムへ触れない。**指定を足すときに対象が実在するかは確かめない。
/// 先回りでフォルダを指定する経路があり、まだ存在しない置き場も
/// 指定できる必要があるため。要件の存在確認の禁止にも整合する。
/// </para>
/// <para>
/// 追加・解除は <c>recent_entries.target_visible</c> の塗り直しまで含めて 1 つの操作として扱う。
/// 呼び出し側で 2 段に分けると、片方だけ済んだ状態が残る。
/// </para>
/// </remarks>
public interface IHiddenRuleRepository
{
    /// <summary>
    /// 指定を一覧する。
    /// </summary>
    /// <param name="pathFilter">
    /// パスの部分一致で絞る。<c>null</c> または空なら全件。大文字小文字は区別しない。
    /// </param>
    /// <remarks>
    /// 並びは「指定した日の降順、同日は <c>path_key</c> 昇順」。
    /// **レコードを 1 件も持たない指定も返す。**先回りで足したフォルダはここでしか解除できない。
    /// </remarks>
    Task<IReadOnlyList<HiddenRule>> ListAsync(
        string? pathFilter = null,
        CancellationToken cancellationToken = default);

    /// <summary>指定の総数。設定画面の件数表示に使う。</summary>
    Task<long> CountAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 指定を足し、該当するレコードを非表示へ塗る。
    /// </summary>
    /// <param name="path">指定するパス（原文）。</param>
    /// <param name="scope">及ぶ範囲。</param>
    /// <returns>保存された指定。同じ <c>(path_key, scope)</c> が既にあればそれを返す（冪等）。</returns>
    Task<HiddenRule> AddAsync(
        string path,
        HiddenScope scope,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 指定を消し、他の指定に該当しないレコードを表示へ戻す。
    /// </summary>
    /// <param name="id">消す指定の ID。</param>
    /// <returns>消したか。既に無ければ <c>false</c>。</returns>
    /// <remarks>
    /// **他の指定にも該当するレコードは非表示のままにする。**ファイル指定とフォルダ配下指定は
    /// 重なり得るため、片方を消しただけで表示へ戻すと、もう片方の指定が効かなくなる。
    /// </remarks>
    Task<bool> RemoveAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 対象パスに当たる指定をすべて返す（詳細パネルの理由表示）。
    /// </summary>
    /// <param name="targetPathKey">正規化した対象パス。</param>
    /// <remarks>
    /// 理由として出す 1 件を選ぶのは <see cref="HiddenRuleMatcher.SelectEffective"/>。
    /// ここでは当たるものをすべて返し、選び方を SQL へ持ち込まない。
    /// </remarks>
    Task<IReadOnlyList<HiddenRule>> FindMatchingAsync(
        string targetPathKey,
        CancellationToken cancellationToken = default);
}
