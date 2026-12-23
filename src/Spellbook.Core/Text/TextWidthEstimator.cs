namespace Spellbook.Core.Text;

/// <summary>
/// 文字列の表示幅の概算。
/// </summary>
/// <remarks>
/// <para>
/// **1 文字あたりの平均幅で割らない。** プロポーショナルフォントでは文字種によって
/// 送り幅が 2 倍以上違う。平均で扱うと、小文字中心のパスでは幅を過大に見積もって
/// 余裕があるのに短縮し、全角や大文字が多いパスでは過小に見積もって収まらなくなる。
/// </para>
/// <para>
/// 実測（Segoe UI 10.667 px、<c>Graphics.MeasureString</c>）との比較。旧来の 6.2 px/文字 一律との差が大きい。
/// </para>
/// <para>
/// 例示のユーザー名は <c>user</c> に置き換えてある。実測値は小文字 4 字の別の名前で測ったもので、
/// 本方式の値は文字種ごとの字数だけで決まるため変わらない。
/// </para>
/// <list type="table">
///   <item><description><c>C:\Users\user\Desktop\</c>（22 字）… 実測 111 px / 本方式 121 px / 旧 136 px</description></item>
///   <item><description><c>C:\Users\user\Documents\GitHub\Spellbook\doc\</c>（45 字）… 実測 235 px / 本方式 246 px / 旧 279 px</description></item>
///   <item><description><c>\\NAS\HOME\GitHub\MyWork\</c>（25 字）… 実測 149 px / 本方式 147 px / 旧 155 px</description></item>
///   <item><description><c>C:\Users\user\Documents\会議\2026\</c>（32 字）… 実測 179 px / 本方式 183 px / 旧 198 px</description></item>
/// </list>
/// <para>
/// 概算である点は変わらない。**わずかに広めに出す**のが安全側で、収まらなかった分は
/// <c>TextTrimming</c> が引き受ける。
/// </para>
/// </remarks>
public static class TextWidthEstimator
{
    /// <summary>全角。フォントサイズと同じ送り幅を持つ。</summary>
    private const double FullWidthRatio = 1.0;

    /// <summary>英大文字。小文字より明らかに広い。</summary>
    private const double UpperCaseRatio = 0.62;

    /// <summary>小文字・数字・記号・区切り。</summary>
    private const double NarrowRatio = 0.5;

    /// <summary>
    /// 表示幅を概算する（ピクセル）。
    /// </summary>
    /// <param name="text">対象の文字列。</param>
    /// <param name="fontSize">フォントサイズ（実効ピクセル）。1em として扱う。</param>
    public static double Estimate(string text, double fontSize)
    {
        ArgumentNullException.ThrowIfNull(text);

        var total = 0.0;
        foreach (var c in text)
        {
            total += RatioOf(c);
        }

        return total * fontSize;
    }

    private static double RatioOf(char c) =>
        IsFullWidth(c) ? FullWidthRatio
        : char.IsUpper(c) ? UpperCaseRatio
        : NarrowRatio;

    /// <summary>
    /// 全角として扱う文字か。
    /// </summary>
    /// <remarks>
    /// 東アジアの文字と全角記号を対象にする。厳密な East Asian Width の判定は行わない。
    /// パスに現れるのはほぼ漢字・かな・ハングルと全角記号で、この範囲で足りる。
    /// </remarks>
    private static bool IsFullWidth(char c) =>
        c is >= '\u1100' and <= '\u115F'      // ハングル字母
            or >= '\u2E80' and <= '\u303E'    // CJK 部首・記号
            or >= '\u3041' and <= '\u33FF'    // ひらがな・カタカナ・互換文字
            or >= '\u3400' and <= '\u4DBF'    // CJK 拡張 A
            or >= '\u4E00' and <= '\u9FFF'    // CJK 統合漢字
            or >= '\uA000' and <= '\uA4CF'    // イ文字
            or >= '\uAC00' and <= '\uD7A3'    // ハングル音節
            or >= '\uF900' and <= '\uFAFF'    // CJK 互換漢字
            or >= '\uFE30' and <= '\uFE6F'    // CJK 互換形・小字形
            or >= '\uFF00' and <= '\uFF60'    // 全角英数・記号
            or >= '\uFFE0' and <= '\uFFE6';   // 全角通貨記号
}
