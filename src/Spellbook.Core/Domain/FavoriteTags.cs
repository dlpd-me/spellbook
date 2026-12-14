using Spellbook.Core.Text;

namespace Spellbook.Core.Domain;

/// <summary>
/// お気に入りのタグの詰め方と取り出し方。
/// </summary>
/// <remarks>
/// <para>
/// **別テーブルへ正規化せず、1 列へ区切り文字で詰める。**前後にも区切りを置くので、
/// <c>instr(tags_key, US || tag || US)</c> が完全一致になる。
/// </para>
/// <para>
/// **SQL と C# で規則を食い違わせない。**照合に使う文字列はどちらもここが作る。
/// <c>HiddenRuleMatcher</c> を 1 か所に集めてあるのと同じ理由。
/// </para>
/// </remarks>
public static class FavoriteTags
{
    /// <summary>
    /// 区切り文字（<c>U+001F</c>、Unit Separator）。
    /// </summary>
    /// <remarks>
    /// **制御文字なのでタグの文字として現れない。**カンマや空白を使うと、
    /// タグに含まれた時点で区切りと見分けが付かなくなる。
    /// </remarks>
    public const char Separator = '';

    /// <summary>1 件のタグとして受け付ける最大の長さ。</summary>
    /// <remarks>上限が無いと、貼り付け 1 回で列が肥大する。表示側も収まらない。</remarks>
    public const int MaxTagLength = 64;

    /// <summary>
    /// タグの列（<c>tags</c> / <c>tags_key</c>）を組み立てる。
    /// </summary>
    /// <param name="tags">タグ。空白のみの要素と重複は落とす。</param>
    /// <returns>原文用と照合用。**どちらもタグが無ければ空文字。**</returns>
    /// <remarks>
    /// <para>
    /// **重複の判定は正規化した値で行う**（要件）。「経理」と「ケイリ」は別物だが、
    /// 「Excel」と「excel」は同じものとして 1 つにまとめる。**残すのは先に現れたほう**で、
    /// 利用者が最初に打った表記を尊重する。
    /// </para>
    /// <para>
    /// **区切りだけの文字列は作らない。**空のときに <c>US</c> 1 つを入れると、
    /// 「タグが 1 つある（中身が空）」と見分けが付かなくなる。
    /// </para>
    /// </remarks>
    public static (string Display, string Key) Pack(IEnumerable<string>? tags)
    {
        if (tags is null)
        {
            return (string.Empty, string.Empty);
        }

        var display = new List<string>();
        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in tags)
        {
            if (Sanitize(raw) is not { } tag)
            {
                continue;
            }

            var key = TextNormalizer.Normalize(tag);
            if (!seen.Add(key))
            {
                continue;
            }

            display.Add(tag);
            keys.Add(key);
        }

        return display.Count == 0
            ? (string.Empty, string.Empty)
            : (Join(display), Join(keys));
    }

    /// <summary>詰めた列を元のタグへ戻す。順序は詰めたときのまま。</summary>
    public static IReadOnlyList<string> Unpack(string? packed) =>
        string.IsNullOrEmpty(packed)
            ? []
            : packed.Split(Separator, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// 完全一致で当てるための照合語を作る（<c>US</c> + タグ + <c>US</c>）。
    /// </summary>
    /// <returns>当てられる形。タグとして成立しなければ <c>null</c>。</returns>
    /// <remarks>
    /// **SQL の <c>instr</c> へ渡すのはこの値。**前後の区切りごと当てるので、
    /// <c>#経理</c> がタグ「経理部」に当たらない。
    /// </remarks>
    public static string? ToMatchKey(string? tag) =>
        Sanitize(tag) is { } sanitized
            ? string.Concat(Separator, TextNormalizer.Normalize(sanitized), Separator)
            : null;

    /// <summary>
    /// 1 件のタグとして受け付けられる形に整える。
    /// </summary>
    /// <returns>整えた値。空白のみ、または区切り文字だけになる場合は <c>null</c>。</returns>
    /// <remarks>
    /// **区切り文字は落とす。**利用者が貼り付けた文字列に紛れ込むと列の構造が壊れる。
    /// </remarks>
    public static string? Sanitize(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        var stripped = tag.Replace(Separator.ToString(), string.Empty, StringComparison.Ordinal).Trim();

        if (stripped.Length == 0)
        {
            return null;
        }

        return stripped.Length <= MaxTagLength ? stripped : stripped[..MaxTagLength];
    }

    private static string Join(List<string> values) =>
        string.Concat(Separator, string.Join(Separator, values), Separator);
}
