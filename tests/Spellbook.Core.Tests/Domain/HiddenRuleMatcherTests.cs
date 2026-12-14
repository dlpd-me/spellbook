using Spellbook.Core.Domain;
using Xunit;

namespace Spellbook.Core.Tests.Domain;

/// <summary>
/// 非表示の突き合わせ。
/// </summary>
/// <remarks>
/// SQL 側と同じ規則をここで押さえる。規則が 2 か所にあると片方だけ直して食い違う。
/// </remarks>
public sealed class HiddenRuleMatcherTests
{
    private static readonly DateTimeOffset At = new(2026, 8, 19, 10, 0, 0, TimeSpan.FromHours(9));

    private static HiddenRule Rule(string path, HiddenScope scope) => HiddenRule.Create(path, scope, At);

    private static bool Matches(string rulePath, HiddenScope scope, string targetPath) =>
        HiddenRuleMatcher.Matches(Rule(rulePath, scope), Core.Text.TextNormalizer.NormalizePath(targetPath));

    // ---- path_prefix ----

    [Theory]
    [InlineData(@"c:\temp", @"c:\temp\")]
    [InlineData(@"c:\a\b", @"c:\a\b\")]
    public void BuildPathPrefix_AppendsSeparator(string pathKey, string expected) =>
        Assert.Equal(expected, HiddenRuleMatcher.BuildPathPrefix(pathKey));

    /// <summary>ルートは正規化が区切りを残す。足すと 2 つ続いて配下に当たらなくなる。</summary>
    [Theory]
    [InlineData(@"c:\")]
    [InlineData(@"\\server\share\")]
    public void BuildPathPrefix_KeepsRootAsIs(string pathKey) =>
        Assert.Equal(pathKey, HiddenRuleMatcher.BuildPathPrefix(pathKey));

    [Fact]
    public void BuildPathPrefix_EmptyStaysEmpty() =>
        Assert.Equal(string.Empty, HiddenRuleMatcher.BuildPathPrefix(string.Empty));

    // ---- Exact ----

    [Fact]
    public void Exact_MatchesOnlyTheSamePath()
    {
        Assert.True(Matches(@"C:\temp\a.txt", HiddenScope.Exact, @"C:\temp\a.txt"));
        Assert.False(Matches(@"C:\temp", HiddenScope.Exact, @"C:\temp\a.txt"));
    }

    // ---- Subtree ----

    [Fact]
    public void Subtree_MatchesItselfAndDescendants()
    {
        Assert.True(Matches(@"C:\temp", HiddenScope.Subtree, @"C:\temp"));
        Assert.True(Matches(@"C:\temp", HiddenScope.Subtree, @"C:\temp\a.txt"));
        Assert.True(Matches(@"C:\temp", HiddenScope.Subtree, @"C:\temp\sub\deep\b.txt"));
    }

    /// <summary>区切りを挟むので、名前の頭が同じだけのフォルダには当たらない。</summary>
    [Fact]
    public void Subtree_DoesNotMatchSiblingWithSharedPrefix() =>
        Assert.False(Matches(@"C:\temp", HiddenScope.Subtree, @"C:\temporary\a.txt"));

    /// <summary>
    /// `LIKE` で当てると `_` が任意の 1 文字として効き、別のフォルダに当たってしまう。
    /// </summary>
    [Fact]
    public void Subtree_TreatsUnderscoreAsLiteral()
    {
        Assert.True(Matches(@"C:\my_folder", HiddenScope.Subtree, @"C:\my_folder\a.txt"));
        Assert.False(Matches(@"C:\my_folder", HiddenScope.Subtree, @"C:\myXfolder\a.txt"));
    }

    /// <summary>`%` も同様に文字として扱う。</summary>
    [Fact]
    public void Subtree_TreatsPercentAsLiteral()
    {
        Assert.True(Matches(@"C:\100%", HiddenScope.Subtree, @"C:\100%\a.txt"));
        Assert.False(Matches(@"C:\100%", HiddenScope.Subtree, @"C:\100pct\a.txt"));
    }

    [Fact]
    public void Subtree_MatchesEverythingUnderDriveRoot()
    {
        Assert.True(Matches(@"C:\", HiddenScope.Subtree, @"C:\temp\a.txt"));
        Assert.False(Matches(@"C:\", HiddenScope.Subtree, @"D:\temp\a.txt"));
    }

    /// <summary>正規化を跨いで当たる（`target_path_key` と同じ規則）。</summary>
    [Theory]
    [InlineData(@"c:\TEMP", @"C:\temp\A.TXT")]
    [InlineData(@"C:\temp\", @"c:\TEMP\a.txt")]
    public void Subtree_IgnoresCaseAndTrailingSeparator(string rulePath, string targetPath) =>
        Assert.True(Matches(rulePath, HiddenScope.Subtree, targetPath));

    // ---- 理由の選択----

    /// <summary>
    /// 複数該当したら、より広い <c>Subtree</c> を理由にする。狭いほうを解除しても
    /// 隠れたままで、押しても表示が変わらないため。
    /// </summary>
    [Fact]
    public void SelectEffective_PrefersSubtreeOverExact()
    {
        var exact = Rule(@"C:\temp\a.txt", HiddenScope.Exact);
        var subtree = Rule(@"C:\temp", HiddenScope.Subtree);

        var chosen = HiddenRuleMatcher.SelectEffective([exact, subtree], @"c:\temp\a.txt");

        Assert.Same(subtree, chosen);
    }

    /// <summary><c>Subtree</c> が複数あるときは、より近い親を選ぶ（解除の影響が小さい）。</summary>
    [Fact]
    public void SelectEffective_PrefersNearestSubtree()
    {
        var wide = Rule(@"C:\", HiddenScope.Subtree);
        var near = Rule(@"C:\temp\sub", HiddenScope.Subtree);

        var chosen = HiddenRuleMatcher.SelectEffective([wide, near], @"c:\temp\sub\a.txt");

        Assert.Same(near, chosen);
    }

    [Fact]
    public void SelectEffective_ReturnsNullWhenNothingMatches() =>
        Assert.Null(HiddenRuleMatcher.SelectEffective(
            [Rule(@"C:\other", HiddenScope.Subtree)], @"c:\temp\a.txt"));
}
