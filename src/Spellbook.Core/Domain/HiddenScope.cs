namespace Spellbook.Core.Domain;

/// <summary>
/// 非表示の指定が及ぶ範囲。数値は <c>hidden_rules.scope</c> の格納値と一致させる。
/// </summary>
/// <remarks>
/// 粒度はこの 2 種だけに限る。正規表現や glob は持ち込まない。
/// </remarks>
public enum HiddenScope
{
    /// <summary>対象パスが完全一致するものだけ。</summary>
    Exact = 0,

    /// <summary>指定したフォルダ自身と、その配下すべて。</summary>
    Subtree = 1,
}
