using Spellbook.Core.Domain;
using Spellbook.Core.Text;

namespace Spellbook.Core.Search;

/// <summary>
/// お気に入りの絞り込み条件。
/// </summary>
/// <param name="Terms">素の語。表示名と対象パスへ部分一致で当てる。</param>
/// <param name="TagKeys">
/// <c>#</c> 付きで指定されたタグの照合語。**前後に区切りを含む完全一致の形**
/// （<see cref="FavoriteTags.ToMatchKey"/>）。
/// </param>
/// <remarks>
/// **条件は AND で積む。**打ち消し合う組み合わせは無い（`/all` と `/reveal` のような）。
/// </remarks>
public sealed record FavoriteFilter(IReadOnlyList<string> Terms, IReadOnlyList<string> TagKeys)
{
    public static readonly FavoriteFilter Empty = new([], []);

    public bool IsEmpty => Terms.Count == 0 && TagKeys.Count == 0;

    /// <summary>
    /// 入力欄の文字列を条件へ分解する。
    /// </summary>
    /// <param name="text">入力。空白で区切る。</param>
    /// <remarks>
    /// <para>
    /// **<c>#</c> で始まる語だけをタグとして扱う**。タグと表示名が同じ語を
    /// 持つことがあり、印が無いと狙い分けられない。
    /// </para>
    /// <para>
    /// **<c>#</c> だけの語は捨てる。**当たる先が無く、素の語として扱うと
    /// 「<c>#</c> を含む表示名」に当たってしまう。
    /// </para>
    /// <para>
    /// ワイルドカード・除外・引用は解釈しない。対象が数十件の
    /// 一覧に構文を足す理由が無い（アプリ一覧と同じ扱い）。
    /// </para>
    /// </remarks>
    public static FavoriteFilter Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Empty;
        }

        var terms = new List<string>();
        var tagKeys = new List<string>();

        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.StartsWith('#'))
            {
                // `#` だけなら当たる先が無い。素の語へ落とさず捨てる。
                if (FavoriteTags.ToMatchKey(word[1..]) is { } key && !tagKeys.Contains(key, StringComparer.Ordinal))
                {
                    tagKeys.Add(key);
                }

                continue;
            }

            var term = TextNormalizer.Normalize(word);
            if (term.Length > 0 && !terms.Contains(term, StringComparer.Ordinal))
            {
                terms.Add(term);
            }
        }

        return terms.Count == 0 && tagKeys.Count == 0 ? Empty : new FavoriteFilter(terms, tagKeys);
    }

    /// <summary>
    /// 1 件が条件に当たるか。
    /// </summary>
    /// <param name="entry">対象。</param>
    /// <param name="matchTagsWithoutHash">
    /// 素の語もタグへ当てるか（設定。既定はオフ）。**オン時のタグ側は部分一致**にする
    /// （印を付けていない以上「狙って書いた」とは限らないため）。
    /// </param>
    /// <remarks>
    /// **SQL ではなくメモリ上で判定する。**お気に入りは全件をメモリに載せる規模で、
    /// 並びも利用者の指定なので、絞り込みのたびに問い合わせる理由が無い。
    /// タグの照合規則を <see cref="FavoriteTags"/> に集めてあるので、SQL 側と食い違わない。
    /// </remarks>
    public bool Matches(FavoriteEntry entry, bool matchTagsWithoutHash = false)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (IsEmpty)
        {
            return true;
        }

        var tagsKey = PackedTagKey(entry);

        foreach (var tagKey in TagKeys)
        {
            // 前後の区切りごと当てる。`#経理` は「経理部」に当たらない。
            if (!tagsKey.Contains(tagKey, StringComparison.Ordinal))
            {
                return false;
            }
        }

        foreach (var term in Terms)
        {
            var hit = entry.DisplayNameKey.Contains(term, StringComparison.Ordinal)
                || entry.TargetPathKey.Contains(term, StringComparison.Ordinal)
                || (matchTagsWithoutHash && tagsKey.Contains(term, StringComparison.Ordinal));

            if (!hit)
            {
                return false;
            }
        }

        return true;
    }

    private static string PackedTagKey(FavoriteEntry entry) => FavoriteTags.Pack(entry.Tags).Key;
}
