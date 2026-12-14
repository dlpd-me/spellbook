namespace Spellbook.Core.Domain;

/// <summary>
/// 非表示の指定と対象パスの突き合わせ。
/// </summary>
/// <remarks>
/// <para>
/// **SQL 側と同じ規則をここに一本化する。**塗り直しは SQL で行うが、詳細パネルは
/// 「いま出している対象が、どの指定で隠れているか」を C# 側で決める必要がある。
/// 規則が 2 か所にあると片方だけ直して食い違う。
/// </para>
/// <para>
/// 前方一致に <c>LIKE</c> を使わない。パスに含まれる <c>_</c> や <c>%</c> が
/// メタ文字として効いてしまうため、区切りを足した接頭辞との等値比較で判定する。
/// </para>
/// </remarks>
public static class HiddenRuleMatcher
{
    /// <summary>パス区切りとして扱う文字。</summary>
    private static readonly char[] Separators = ['\\', '/'];

    /// <summary>
    /// 前方一致に使う接頭辞を組み立てる。
    /// </summary>
    /// <param name="pathKey">正規化済みの指定パス。</param>
    /// <returns>末尾が区切りでなければ <c>\</c> を足したもの。区切りで終わっていればそのまま。</returns>
    /// <remarks>
    /// ルート（<c>c:\</c>、<c>\\server\share\</c>）は正規化が末尾の区切りを残す。
    /// そこへさらに足すと区切りが 2 つ続き、配下のどのパスにも当たらなくなる。
    /// </remarks>
    public static string BuildPathPrefix(string pathKey)
    {
        ArgumentNullException.ThrowIfNull(pathKey);

        if (pathKey.Length == 0)
        {
            return string.Empty;
        }

        return Array.IndexOf(Separators, pathKey[^1]) >= 0
            ? pathKey
            : pathKey + '\\';
    }

    /// <summary>
    /// 指定が対象パスに当たるか。
    /// </summary>
    /// <param name="rule">非表示の指定。</param>
    /// <param name="targetPathKey">正規化済みの対象パス。</param>
    public static bool Matches(HiddenRule rule, string targetPathKey)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(targetPathKey);

        if (string.Equals(rule.PathKey, targetPathKey, StringComparison.Ordinal))
        {
            // Exact / Subtree のどちらでも、指定したパス自身は当たる。
            return true;
        }

        if (rule.Scope != HiddenScope.Subtree)
        {
            return false;
        }

        // 区切りを含めた接頭辞で見る。`c:\temp` の指定が `c:\temporary\a.txt` に当たらない。
        return rule.PathPrefix.Length > 0
            && targetPathKey.StartsWith(rule.PathPrefix, StringComparison.Ordinal);
    }

    /// <summary>
    /// 対象が隠れている理由として出す指定を 1 つ選ぶ。
    /// </summary>
    /// <param name="rules">突き合わせる指定。</param>
    /// <param name="targetPathKey">正規化済みの対象パス。</param>
    /// <returns>当たる指定が無ければ <c>null</c>。</returns>
    /// <remarks>
    /// **複数該当したときは、より広い <see cref="HiddenScope.Subtree"/> を選ぶ。**狭いほうを
    /// 解除しても広いほうで隠れたままになり、押しても表示が変わらないため。
    /// <c>Subtree</c> が複数あるときは接頭辞が長いもの（より近い親）を選ぶ。解除の影響が
    /// 小さいほうから外せる。
    /// </remarks>
    public static HiddenRule? SelectEffective(IEnumerable<HiddenRule> rules, string targetPathKey)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(targetPathKey);

        HiddenRule? best = null;

        foreach (var rule in rules)
        {
            if (!Matches(rule, targetPathKey))
            {
                continue;
            }

            if (best is null || IsPreferred(rule, best))
            {
                best = rule;
            }
        }

        return best;
    }

    /// <summary><paramref name="candidate"/> を <paramref name="current"/> より優先するか。</summary>
    private static bool IsPreferred(HiddenRule candidate, HiddenRule current)
    {
        if (candidate.Scope != current.Scope)
        {
            return candidate.Scope == HiddenScope.Subtree;
        }

        // 同じ範囲なら、より近い親（接頭辞が長いほう）を選ぶ。
        return candidate.PathPrefix.Length > current.PathPrefix.Length;
    }
}
