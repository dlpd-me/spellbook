using Spellbook.Core.Domain;
using Spellbook.Core.Search;
using Xunit;

namespace Spellbook.Core.Tests.Search;

/// <summary>お気に入りの絞り込み。</summary>
public sealed class FavoriteFilterTests
{
    private static FavoriteEntry Entry(
        string displayName = "今期の予算",
        string targetPath = @"C:\work\経理\2026年度_予算.xlsx",
        params string[] tags) =>
        FavoriteEntry.Create(displayName, targetPath, TargetKind.File, tags);

    // ---- 解析 ----

    [Fact]
    public void Parse_SplitsPlainWordsAndTags()
    {
        var filter = FavoriteFilter.Parse("予算 #経理");

        Assert.Equal(["予算"], filter.Terms);
        Assert.Single(filter.TagKeys);
    }

    [Fact]
    public void Parse_OfEmptyIsEmpty()
    {
        Assert.True(FavoriteFilter.Parse(null).IsEmpty);
        Assert.True(FavoriteFilter.Parse("   ").IsEmpty);
    }

    [Fact]
    public void Parse_DropsABareHash()
    {
        // 当たる先が無い。素の語へ落とすと「# を含む表示名」に当たってしまう。
        Assert.True(FavoriteFilter.Parse("#").IsEmpty);
    }

    [Fact]
    public void Parse_FoldsCaseForPlainWords()
    {
        Assert.Equal(["excel"], FavoriteFilter.Parse("EXCEL").Terms);
    }

    [Fact]
    public void Parse_DropsDuplicates()
    {
        var filter = FavoriteFilter.Parse("予算 予算 #経理 #経理");

        Assert.Single(filter.Terms);
        Assert.Single(filter.TagKeys);
    }

    [Fact]
    public void Parse_DoesNotInterpretWildcards()
    {
        // ワイルドカード・除外・引用は持ち込まない。
        var filter = FavoriteFilter.Parse("*予算* -会議 \"引用\"");

        Assert.Equal(["*予算*", "-会議", "\"引用\""], filter.Terms);
    }

    // ---- 素の語 ----

    [Fact]
    public void Matches_PlainWordHitsTheDisplayName()
    {
        Assert.True(FavoriteFilter.Parse("今期").Matches(Entry()));
    }

    [Fact]
    public void Matches_PlainWordHitsThePath()
    {
        Assert.True(FavoriteFilter.Parse("xlsx").Matches(Entry()));
    }

    [Fact]
    public void Matches_PlainWordIgnoresCase()
    {
        Assert.True(FavoriteFilter.Parse("XLSX").Matches(Entry()));
    }

    [Fact]
    public void Matches_PlainWordDoesNotHitTagsByDefault()
    {
        // 既定はオフ。タグを狙うには `#` が要る。
        var entry = Entry("資料", @"C:\work\a.txt", "経理");

        Assert.False(FavoriteFilter.Parse("経理").Matches(entry));
    }

    [Fact]
    public void Matches_PlainWordHitsTagsWhenTheSettingIsOn()
    {
        var entry = Entry("資料", @"C:\work\a.txt", "経理");

        Assert.True(FavoriteFilter.Parse("経理").Matches(entry, matchTagsWithoutHash: true));
    }

    [Fact]
    public void Matches_TagIsPartialWhenTheSettingIsOn()
    {
        // **印を付けていない以上「狙って書いた」とは限らない**ので部分一致にする。
        var entry = Entry("資料", @"C:\work\a.txt", "経理部");

        Assert.True(FavoriteFilter.Parse("経理").Matches(entry, matchTagsWithoutHash: true));
    }

    // ---- `#` 付き ----

    [Fact]
    public void Matches_TagIsExact()
    {
        // **これがタグ指定の肝。**`#経理` は「経理部」に当たらない。
        var exact = Entry("資料", @"C:\work\a.txt", "経理");
        var longer = Entry("資料", @"C:\work\a.txt", "経理部");

        Assert.True(FavoriteFilter.Parse("#経理").Matches(exact));
        Assert.False(FavoriteFilter.Parse("#経理").Matches(longer));
    }

    [Fact]
    public void Matches_TagIsExactEvenWithTheSettingOn()
    {
        // 設定は素の語の当て先を広げるだけ。`#` 付きは常に完全一致。
        var longer = Entry("資料", @"C:\work\a.txt", "経理部");

        Assert.False(FavoriteFilter.Parse("#経理").Matches(longer, matchTagsWithoutHash: true));
    }

    [Fact]
    public void Matches_TagIgnoresCase()
    {
        var entry = Entry("資料", @"C:\work\a.txt", "Excel");

        Assert.True(FavoriteFilter.Parse("#excel").Matches(entry));
    }

    [Fact]
    public void Matches_TagWithMetaCharactersIsNotAPattern()
    {
        // タグは利用者が打つ文字列。`_` も `%` も文字として扱う。
        var entry = Entry("資料", @"C:\work\a.txt", "a_b");
        var other = Entry("資料", @"C:\work\a.txt", "axb");

        Assert.True(FavoriteFilter.Parse("#a_b").Matches(entry));
        Assert.False(FavoriteFilter.Parse("#a_b").Matches(other));
    }

    [Fact]
    public void Matches_WithoutTagsFailsATagCondition()
    {
        Assert.False(FavoriteFilter.Parse("#経理").Matches(Entry()));
    }

    // ---- 組み合わせ ----

    [Fact]
    public void Matches_CombinesConditionsWithAnd()
    {
        var entry = Entry("今期の予算", @"C:\work\a.xlsx", "経理", "2026");

        Assert.True(FavoriteFilter.Parse("#経理 予算").Matches(entry));
        Assert.True(FavoriteFilter.Parse("#経理 #2026").Matches(entry));

        // 片方でも外れれば当たらない。
        Assert.False(FavoriteFilter.Parse("#経理 会議").Matches(entry));
        Assert.False(FavoriteFilter.Parse("#会議 予算").Matches(entry));
    }

    [Fact]
    public void Matches_EmptyFilterMatchesEverything()
    {
        Assert.True(FavoriteFilter.Empty.Matches(Entry()));
    }
}
