using Spellbook.Core.Text;
using Xunit;

namespace Spellbook.Core.Tests.Text;

/// <summary>正規化ルールに対する単体テスト。</summary>
public sealed class TextNormalizerTests
{
    [Theory]
    [InlineData("ABC", "abc")]
    [InlineData("MiXeD", "mixed")]
    // 全角ラテン文字も小文字化される。NFC は全角→半角の変換を行わない（NFKC ではない）。
    [InlineData("ＡＢＣ", "ａｂｃ")]
    public void Normalize_LowercasesInvariantly(string input, string expected) =>
        Assert.Equal(expected, TextNormalizer.Normalize(input));

    [Fact]
    public void Normalize_ComposesDecomposedDakuten()
    {
        // "か" + U+3099（結合濁点）は NFC で "が"（U+304C）へ合成される。
        var decomposed = "\u304B\u3099";
        var composed = "\u304C";

        Assert.NotEqual(composed, decomposed);
        Assert.Equal(composed, TextNormalizer.Normalize(decomposed));
        Assert.Equal(TextNormalizer.Normalize(composed), TextNormalizer.Normalize(decomposed));
    }

    [Fact]
    public void Normalize_KeepsHalfWidthAndFullWidthDistinct()
    {
        // NFC は互換分解を行わないため、半角カタカナと全角カタカナは別の文字のまま。
        Assert.NotEqual(TextNormalizer.Normalize("ｱ"), TextNormalizer.Normalize("ア"));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    public void Normalize_HandlesEmpty(string? input, string expected) =>
        Assert.Equal(expected, TextNormalizer.Normalize(input));

    [Theory]
    [InlineData(@"C:\dir\", @"c:\dir")]
    [InlineData(@"C:\dir\sub\", @"c:\dir\sub")]
    [InlineData(@"C:\dir\file.txt", @"c:\dir\file.txt")]
    [InlineData(@"C:\dir/", @"c:\dir")]
    public void NormalizePath_RemovesSingleTrailingSeparator(string input, string expected) =>
        Assert.Equal(expected, TextNormalizer.NormalizePath(input));

    [Theory]
    [InlineData(@"C:\", @"c:\")]
    [InlineData(@"D:\", @"d:\")]
    [InlineData(@"\", @"\")]
    [InlineData(@"\\", @"\\")]
    public void NormalizePath_KeepsRoot(string input, string expected) =>
        Assert.Equal(expected, TextNormalizer.NormalizePath(input));

    [Fact]
    public void NormalizePath_KeepsUncShareUnchanged()
    {
        Assert.Equal(@"\\server\share", TextNormalizer.NormalizePath(@"\\Server\Share"));
        Assert.Equal(@"\\server\share", TextNormalizer.NormalizePath(@"\\Server\Share\"));
    }

    [Fact]
    public void NormalizePath_RemovesOnlyOneSeparator()
    {
        Assert.Equal(@"c:\dir\", TextNormalizer.NormalizePath(@"C:\dir\\"));
    }

    [Theory]
    [InlineData("100%", @"100\%")]
    [InlineData("a_b", @"a\_b")]
    [InlineData(@"a\b", @"a\\b")]
    [InlineData("plain", "plain")]
    public void EscapeLikePattern_EscapesSpecialCharacters(string input, string expected) =>
        Assert.Equal(expected, TextNormalizer.EscapeLikePattern(input));

    [Theory]
    [InlineData(@"C:\dir\file.txt", "file.txt")]
    [InlineData(@"C:\dir\sub\", "sub")]
    [InlineData(@"\\server\share\doc.pdf", "doc.pdf")]
    // ルートは末尾区切りを落とした形を返す。
    [InlineData(@"C:\", "C:")]
    [InlineData("file.txt", "file.txt")]
    public void GetDisplayName_ReturnsLastSegment(string input, string expected) =>
        Assert.Equal(expected, TextNormalizer.GetDisplayName(input));

    [Theory]
    [InlineData(@"C:\dir\file.TXT", "txt")]
    [InlineData(@"C:\dir\archive.tar.gz", "gz")]
    [InlineData(@"C:\dir\noext", "")]
    [InlineData(@"C:\dir\.hidden", "")]
    [InlineData(@"C:\dir\trailing.", "")]
    [InlineData(@"C:\dir\sub\", "")]
    public void GetExtension_ReturnsLowercaseWithoutDot(string input, string expected) =>
        Assert.Equal(expected, TextNormalizer.GetExtension(input));

    [Fact]
    public void ToContainsPattern_WrapsWithWildcards() =>
        Assert.Equal(@"%50\%off%", TextNormalizer.ToContainsPattern("50%off"));

    // ---- GetParentPath----

    [Theory]
    [InlineData(@"C:\dir\a.txt", @"C:\dir\")]
    [InlineData(@"C:\dir\sub\", @"C:\dir\")]
    [InlineData(@"C:\a.txt", @"C:\")]
    [InlineData(@"\\server\share\dir\a.txt", @"\\server\share\dir\")]
    public void GetParentPath_ReturnsParentWithSeparator(string path, string expected) =>
        Assert.Equal(expected, TextNormalizer.GetParentPath(path));

    /// <summary>ルート自身には親が無い。区切りを落とすと別の意味のパスになる。</summary>
    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"\")]
    [InlineData(@"\\")]
    [InlineData("memo.txt")]
    public void GetParentPath_ReturnsNullWhenThereIsNoParent(string path) =>
        Assert.Null(TextNormalizer.GetParentPath(path));
}
