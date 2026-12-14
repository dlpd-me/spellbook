using Spellbook.Core.Text;
using Xunit;

namespace Spellbook.Core.Tests.Text;

/// <summary>表示幅の概算のテスト。</summary>
public sealed class TextWidthEstimatorTests
{
    /// <summary>パスの文字寸法（<c>MainWindow.xaml</c> の <c>PathText</c>）。</summary>
    private const double FontSize = 10.667;

    /// <summary>
    /// Segoe UI 10.667 px での実測値（開発機、<c>Graphics.MeasureString</c>）。
    /// </summary>
    /// <remarks>
    /// 概算なので厳密一致は求めない。**系統的に外していないこと**を見る。
    /// 旧来の「6.2 px/文字 一律」はこの表に対して +17〜23% 外していた。
    /// パスのユーザー名は <c>user</c> に置き換えてある。実測値は小文字 4 字の別の名前で測ったもので、
    /// 概算は文字種ごとの字数だけで決まるため、置き換えても結果は変わらない。
    /// </remarks>
    [Theory]
    [InlineData(@"C:\Users\user\Desktop\", 111)]
    [InlineData(@"C:\Users\user\Documents\GitHub\Spellbook\doc\", 235)]
    [InlineData(@"C:\Users\user\AppData\Roaming\Microsoft\Windows\Recent\", 292)]
    [InlineData(@"\\MAC\HOME\GitHub\MyWork\", 151)]
    [InlineData(@"C:\Users\user\Documents\会議\2026\", 179)]
    [InlineData(@"C:\Users\user\Desktop\1234567890\", 172)]
    public void Estimate_IsWithinFifteenPercentOfTheMeasuredWidth(string text, double measured)
    {
        var estimated = TextWidthEstimator.Estimate(text, FontSize);
        var error = Math.Abs(estimated - measured) / measured;

        Assert.True(
            error <= 0.15,
            $"{text}: 実測 {measured} px に対し概算 {estimated:N0} px（誤差 {error:P0}）");
    }

    [Fact]
    public void Estimate_CountsFullWidthCharactersAsTwiceTheNarrowOnes()
    {
        // 全角が混ざるパスで幅を過小に見積もると、収まらない候補を選んで末尾が切れる。
        var narrow = TextWidthEstimator.Estimate("aaaa", FontSize);
        var wide = TextWidthEstimator.Estimate("会議資料", FontSize);

        Assert.Equal(narrow * 2, wide, precision: 6);
    }

    [Fact]
    public void Estimate_TreatsUpperCaseAsWiderThanLowerCase()
    {
        Assert.True(
            TextWidthEstimator.Estimate("MMMM", FontSize)
            > TextWidthEstimator.Estimate("mmmm", FontSize));
    }

    [Theory]
    [InlineData("ひらがな")]
    [InlineData("カタカナ")]
    [InlineData("漢字")]
    [InlineData("한글")]
    [InlineData("ＡＢＣ")]
    public void Estimate_TreatsEastAsianTextAsFullWidth(string text)
    {
        Assert.Equal(text.Length * FontSize, TextWidthEstimator.Estimate(text, FontSize), precision: 6);
    }

    [Fact]
    public void Estimate_OfEmptyTextIsZero() =>
        Assert.Equal(0, TextWidthEstimator.Estimate(string.Empty, FontSize));

    [Fact]
    public void Estimate_ScalesWithTheFontSize()
    {
        var single = TextWidthEstimator.Estimate("abc", 10);
        var doubled = TextWidthEstimator.Estimate("abc", 20);

        Assert.Equal(single * 2, doubled, precision: 6);
    }
}
