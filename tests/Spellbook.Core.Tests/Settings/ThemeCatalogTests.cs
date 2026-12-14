using System.Globalization;
using Spellbook.Core.Settings;
using Xunit;

namespace Spellbook.Core.Tests.Settings;

/// <summary>テーマの一覧。</summary>
public sealed class ThemeCatalogTests
{
    [Fact]
    public void All_ListsEveryThemeExactlyOnce()
    {
        // 設定画面とメニューはこの一覧から作る。漏れると選べないテーマが残る。
        Assert.Equal(
            Enum.GetValues<AppTheme>().OrderBy(t => t),
            ThemeCatalog.All.Select(e => e.Theme).OrderBy(t => t));
    }

    [Fact]
    public void All_StartsWithTheWindowsThemesInTheirOldOrder()
    {
        // 「システムに従う」が既定で先頭。Windows の 2 つが続く。
        Assert.Equal(
            [AppTheme.System, AppTheme.Light, AppTheme.Dark],
            ThemeCatalog.All.Take(3).Select(e => e.Theme));
    }

    [Theory]
    [InlineData(AppTheme.System, "システムに従う")]
    [InlineData(AppTheme.Light, "Windows ライト")]
    [InlineData(AppTheme.Dark, "Windows ダーク")]
    [InlineData(AppTheme.TokyoNightLight, "TokyoNight ライト")]
    [InlineData(AppTheme.TokyoNightDark, "TokyoNight ダーク")]
    [InlineData(AppTheme.GitHubLight, "GitHub ライト")]
    [InlineData(AppTheme.GitHubDark, "GitHub ダーク")]
    [InlineData(AppTheme.VSCodeLight, "VSCode ライト")]
    [InlineData(AppTheme.VSCodeDark, "VSCode ダーク")]
    [InlineData(AppTheme.Spellbook, "Spellbook")]
    public void Get_ReturnsTheDisplayName(AppTheme theme, string name) =>
        Assert.Equal(name, ThemeCatalog.Get(theme).DisplayName);

    [Theory]
    [InlineData(AppTheme.System)]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void WindowsThemes_HaveNoPalette(AppTheme theme) =>
        // Windows の配色そのもの。色を差し替えない。
        Assert.Null(ThemeCatalog.Get(theme).Palette);

    [Theory]
    [InlineData(AppTheme.TokyoNightLight, false)]
    [InlineData(AppTheme.TokyoNightDark, true)]
    [InlineData(AppTheme.GitHubLight, false)]
    [InlineData(AppTheme.GitHubDark, true)]
    [InlineData(AppTheme.VSCodeLight, false)]
    [InlineData(AppTheme.VSCodeDark, true)]
    [InlineData(AppTheme.Spellbook, true)]
    public void AddedThemes_SitOnTheMatchingWindowsBase(AppTheme theme, bool dark) =>
        Assert.Equal(dark, ThemeCatalog.Get(theme).Palette!.IsDark);

    [Fact]
    public void Get_FallsBackToSystemForAnUnknownValue() =>
        Assert.Equal(AppTheme.System, ThemeCatalog.Get((AppTheme)999).Theme);

    [Fact]
    public void IndexOf_MatchesThePositionInAll()
    {
        for (var i = 0; i < ThemeCatalog.All.Count; i++)
        {
            Assert.Equal(i, ThemeCatalog.IndexOf(ThemeCatalog.All[i].Theme));
        }
    }

    public static TheoryData<AppTheme> AddedThemes =>
        [.. ThemeCatalog.All.Where(e => e.Palette is not null).Select(e => e.Theme)];

    [Theory]
    [MemberData(nameof(AddedThemes))]
    public void Palette_ColorsAreSixDigitHex(AppTheme theme)
    {
        var p = ThemeCatalog.Get(theme).Palette!;
        foreach (var color in Colors(p))
        {
            Assert.Matches("^#[0-9A-F]{6}$", color);
        }
    }

    [Theory]
    [MemberData(nameof(AddedThemes))]
    public void Palette_TextIsReadableOnTheBackgroundAndTheSelection(AppTheme theme)
    {
        // 本文と地・入力欄は WCAG AA（4.5:1）を満たす。満たさないと読めない。
        var p = ThemeCatalog.Get(theme).Palette!;

        Assert.True(Contrast(p.Text, p.Background) >= 4.5, $"本文/地 {Contrast(p.Text, p.Background):F2}");

        Assert.True(Contrast(p.Text, p.Input) >= 4.5, $"本文/入力欄 {Contrast(p.Text, p.Input):F2}");

        // 選択行の地は元の配色の値を使うため 3:1 を下限にする（TokyoNight ライトの選択色が 3.3:1）。
        // 選択は左の印と網掛けの両方で示すので、文字の読みやすさだけに頼らない。
        Assert.True(Contrast(p.Text, p.Selection) >= 3.0, $"本文/選択 {Contrast(p.Text, p.Selection):F2}");

        // 補足の文字（パス）も 3:1 を下限にする。
        Assert.True(
            Contrast(p.TextSecondary, p.Background) >= 3.0,
            $"補足/地 {Contrast(p.TextSecondary, p.Background):F2}");
    }

    private static IEnumerable<string> Colors(ThemePalette p) =>
    [
        p.Background, p.Surface, p.Input, p.Stroke, p.Text, p.TextSecondary, p.TextTertiary,
        p.Accent, p.OnAccent, p.Hover, p.Selection, p.TextSelection,
    ];

    private static double Contrast(string a, string b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        var value = int.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        static double Channel(int c)
        {
            var s = c / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel((value >> 16) & 0xFF))
            + (0.7152 * Channel((value >> 8) & 0xFF))
            + (0.0722 * Channel(value & 0xFF));
    }
}
