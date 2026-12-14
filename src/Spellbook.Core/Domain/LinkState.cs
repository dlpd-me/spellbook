namespace Spellbook.Core.Domain;

/// <summary>
/// リンク先の存在状態。数値は <c>recent_entries.link_state</c> の格納値と一致させる。
/// </summary>
/// <remarks>
/// <para>
/// 更新の契機は「開く」操作の結果と、同期の upsert での再使用検知だけ。
/// **存在確認はしない。**
/// </para>
/// <para>
/// <see cref="Missing"/> の行は既定の表示・検索から外れる。この値の更新は
/// 同じ対象パスを指すレコードすべてへ及ぼす。
/// </para>
/// </remarks>
public enum LinkState
{
    Unknown = 0,
    Exists = 1,
    Missing = 2,
}
