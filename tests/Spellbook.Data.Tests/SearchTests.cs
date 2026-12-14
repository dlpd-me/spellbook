using Spellbook.Core.Domain;
using Spellbook.Core.Search;
using Xunit;

namespace Spellbook.Data.Tests;

/// <summary>検索の絞り込み・集約・並び順のテスト。</summary>
public sealed class SearchTests
{
    private static SearchQuery Query(
        TargetKindFilter kind = TargetKindFilter.Any,
        string? extension = null,
        DateOnly? from = null,
        DateOnly? to = null,
        LinkStateFilter linkState = LinkStateFilter.ExcludeMissing,
        TermTarget target = TermTarget.NameAndPath,
        params string[] terms) =>
        new(kind, extension, from, to, [.. terms.Select(Term)], linkState, target);

    /// <summary>検索語を作る。実際の入力と同じくパーサを通した形にする。</summary>
    private static SearchTerm Term(string text)
    {
        var excluded = text.Length > 1 && text[0] == '-';
        var body = excluded ? text[1..] : text;

        return new SearchTerm(
            Core.Text.TextNormalizer.ToSearchPattern(Core.Text.TextNormalizer.Normalize(body), true),
            excluded);
    }

    private static Task<IReadOnlyList<SearchResultItem>> SearchAsync(TestDatabase db, SearchQuery query, int limit = 50) =>
        db.Repository.SearchAsync(query, cursor: null, limit);

    [Fact]
    public async Task NoConditions_ReturnsEverythingNewestFirst()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\old.txt", lastUsedAt: TestDatabase.BaseTime.AddDays(-2)),
            TestDatabase.Entry(@"C:\a\new.txt", lastUsedAt: TestDatabase.BaseTime),
            TestDatabase.Entry(@"C:\a\mid.txt", lastUsedAt: TestDatabase.BaseTime.AddDays(-1)),
        ]);

        var results = await SearchAsync(db, Query());

        Assert.Equal([@"C:\a\new.txt", @"C:\a\mid.txt", @"C:\a\old.txt"], results.Select(r => r.TargetPath));
    }

    [Fact]
    public async Task SameLastUsedAt_IsOrderedByTargetPathAscending()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\c.txt"),
            TestDatabase.Entry(@"C:\a\a.txt"),
            TestDatabase.Entry(@"C:\a\b.txt"),
        ]);

        var results = await SearchAsync(db, Query());

        Assert.Equal([@"C:\a\a.txt", @"C:\a\b.txt", @"C:\a\c.txt"], results.Select(r => r.TargetPath));
    }

    [Fact]
    public async Task SameTargetPath_IsAggregatedIntoOneRow()
    {
        // 同じ対象を別の日に使うと別レコードになり、検索時に 1 行へ集約する。
        await using var db = TestDatabase.CreateWithSchema();
        var newest = TestDatabase.BaseTime;

        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\memo.txt", lastUsedAt: newest.AddDays(-2), shortcutCreatedAt: newest.AddDays(-2)),
            TestDatabase.Entry(@"C:\a\memo.txt", lastUsedAt: newest.AddDays(-1), shortcutCreatedAt: newest.AddDays(-1)),
            TestDatabase.Entry(@"C:\a\memo.txt", lastUsedAt: newest, shortcutCreatedAt: newest),
        ]);

        var item = Assert.Single(await SearchAsync(db, Query()));

        Assert.Equal(3, item.SourceCount);
        Assert.Equal(newest, item.LastUsedAt);
    }

    [Fact]
    public async Task AggregatedRow_TakesDisplayColumnsFromNewestRecord()
    {
        // SQLite のベアカラムは min()/max() の集約がちょうど 1 つのときだけ
        // 最大値を持つ行の値を返す。集約を足すとこの保証が壊れる。
        await using var db = TestDatabase.CreateWithSchema();
        var newest = TestDatabase.BaseTime;

        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\memo.txt", lastUsedAt: newest.AddDays(-1),
                shortcutCreatedAt: newest.AddDays(-1), displayName: "古い表示名"),
            TestDatabase.Entry(@"C:\a\memo.txt", lastUsedAt: newest,
                shortcutCreatedAt: newest, displayName: "新しい表示名"),
        ]);

        var item = Assert.Single(await SearchAsync(db, Query()));

        Assert.Equal("新しい表示名", item.DisplayName);
    }

    [Theory]
    [InlineData(TargetKindFilter.FileOnly, 2)]
    [InlineData(TargetKindFilter.FolderOnly, 1)]
    [InlineData(TargetKindFilter.Any, 3)]
    public async Task Kind_FiltersResults(TargetKindFilter kind, int expected)
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\1.txt"),
            TestDatabase.Entry(@"C:\a\2.txt"),
            TestDatabase.Entry(@"C:\a\folder", kind: TargetKind.Folder),
        ]);

        Assert.Equal(expected, (await SearchAsync(db, Query(kind))).Count);
    }

    [Fact]
    public async Task Extension_FiltersResults()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\1.txt"),
            TestDatabase.Entry(@"C:\a\2.docx"),
            TestDatabase.Entry(@"C:\a\3.TXT"),
        ]);

        var results = await SearchAsync(db, Query(extension: "txt"));

        Assert.Equal(2, results.Count);
    }

    [Fact]
    public async Task DateRange_IsInclusiveOnBothEnds()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var day = new DateTimeOffset(2026, 8, 9, 12, 0, 0, TimeSpan.FromHours(9));

        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\before.txt", lastUsedAt: day.AddDays(-1)),
            TestDatabase.Entry(@"C:\a\start.txt", lastUsedAt: day),
            TestDatabase.Entry(@"C:\a\end.txt", lastUsedAt: day.AddDays(2)),
            TestDatabase.Entry(@"C:\a\after.txt", lastUsedAt: day.AddDays(3)),
        ]);

        var results = await SearchAsync(
            db, Query(from: new DateOnly(2026, 8, 9), to: new DateOnly(2026, 8, 11)));

        Assert.Equal([@"C:\a\end.txt", @"C:\a\start.txt"], results.Select(r => r.TargetPath));
    }

    [Fact]
    public async Task Term_MatchesDisplayNameOrPath()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\projects\readme.md"),          // パスにヒット
            TestDatabase.Entry(@"C:\other\project-plan.txt"),      // 表示名にヒット
            TestDatabase.Entry(@"C:\other\unrelated.txt"),
        ]);

        var results = await SearchAsync(db, Query(terms: "project"));

        Assert.Equal(2, results.Count);
        Assert.DoesNotContain(@"C:\other\unrelated.txt", results.Select(r => r.TargetPath));
    }

    [Fact]
    public async Task MultipleTerms_AreCombinedWithAnd()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\2026-予算-会議.xlsx"),
            TestDatabase.Entry(@"C:\a\2026-予算.xlsx"),
            TestDatabase.Entry(@"C:\a\会議.xlsx"),
        ]);

        var results = await SearchAsync(db, Query(terms: ["予算", "会議"]));

        Assert.Equal(@"C:\a\2026-予算-会議.xlsx", Assert.Single(results).TargetPath);
    }

    [Fact]
    public async Task Term_IsCaseInsensitive()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync([TestDatabase.Entry(@"C:\a\ReadMe.MD")]);

        Assert.Single(await SearchAsync(db, Query(terms: "readme")));
    }

    [Theory]
    [InlineData("100%")]
    [InlineData("a_b")]
    [InlineData(@"back\slash")]
    public async Task LikeSpecialCharacters_AreTreatedAsLiterals(string literal)
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry($@"C:\a\{literal}.txt"),
            TestDatabase.Entry(@"C:\a\decoy.txt"),
        ]);

        var results = await SearchAsync(db, Query(terms: literal));

        Assert.Equal($@"C:\a\{literal}.txt", Assert.Single(results).TargetPath);
    }

    [Fact]
    public async Task Underscore_DoesNotMatchArbitraryCharacter()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync([TestDatabase.Entry(@"C:\a\axb.txt")]);

        // エスケープしていなければ "a_b" は "axb" にヒットしてしまう。
        Assert.Empty(await SearchAsync(db, Query(terms: "a_b")));
    }

    [Fact]
    public async Task CombinedConditions_AreAllApplied()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var day = new DateTimeOffset(2026, 8, 9, 12, 0, 0, TimeSpan.FromHours(9));

        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\予算.xlsx", lastUsedAt: day),
            TestDatabase.Entry(@"C:\a\予算.docx", lastUsedAt: day),
            TestDatabase.Entry(@"C:\a\予算.xlsx", lastUsedAt: day.AddDays(-5), shortcutCreatedAt: day.AddDays(-5)),
            TestDatabase.Entry(@"C:\a\会議", kind: TargetKind.Folder, lastUsedAt: day),
        ]);

        var results = await SearchAsync(
            db,
            Query(extension: "xlsx", from: new DateOnly(2026, 8, 9), to: new DateOnly(2026, 8, 9), terms: "予算"));

        Assert.Equal(@"C:\a\予算.xlsx", Assert.Single(results).TargetPath);
    }

    [Fact]
    public async Task Limit_IsHonoured()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
            [.. Enumerable.Range(0, 30).Select(i => TestDatabase.Entry($@"C:\a\{i:D3}.txt"))]);

        Assert.Equal(10, (await SearchAsync(db, Query(), limit: 10)).Count);
    }

    [Fact]
    public async Task EmptyDatabase_ReturnsNoResults()
    {
        await using var db = TestDatabase.CreateWithSchema();

        Assert.Empty(await SearchAsync(db, Query()));
    }

    // ---- ワイルドカードと除外----

    [Theory]
    [InlineData("memo*2026", @"C:\a\memo-draft-2026.txt")]
    [InlineData("memo*", @"C:\a\memo-draft-2026.txt")]
    [InlineData("*2026", @"C:\a\memo-draft-2026.txt")]
    public async Task Asterisk_MatchesAnyRun(string term, string expected)
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\memo-draft-2026.txt"),
            TestDatabase.Entry(@"C:\a\other.txt"),
        ]);

        var results = await SearchAsync(db, Query(terms: term));

        Assert.Equal(expected, Assert.Single(results).TargetPath);
    }

    [Fact]
    public async Task Question_MatchesExactlyOneCharacter()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\memo1.txt"),
            TestDatabase.Entry(@"C:\a\memo12.txt"),
        ]);

        var results = await SearchAsync(db, Query(terms: "memo?.txt"));

        Assert.Equal(@"C:\a\memo1.txt", Assert.Single(results).TargetPath);
    }

    [Fact]
    public async Task PercentAndUnderscore_StayLiteral()
    {
        // 利用者が書いた % と _ は文字として扱う。ワイルドカードは * と ? だけ。
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\100%.txt"),
            TestDatabase.Entry(@"C:\a\100yen.txt"),
        ]);

        var results = await SearchAsync(db, Query(terms: "100%"));

        Assert.Equal(@"C:\a\100%.txt", Assert.Single(results).TargetPath);
    }

    [Fact]
    public async Task LeadingHyphen_ExcludesMatches()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\memo.txt"),
            TestDatabase.Entry(@"C:\a\memo.bak"),
        ]);

        var results = await SearchAsync(db, Query(terms: ["memo", "-bak"]));

        Assert.Equal(@"C:\a\memo.txt", Assert.Single(results).TargetPath);
    }

    [Fact]
    public async Task OnlyExclusions_ReturnEverythingElse()
    {
        // 除外語しかない場合は、全件から除外した残りが結果になる。
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\keep.txt"),
            TestDatabase.Entry(@"C:\a\drop.tmp"),
        ]);

        var results = await SearchAsync(db, Query(terms: "-tmp"));

        Assert.Equal(@"C:\a\keep.txt", Assert.Single(results).TargetPath);
    }

    [Fact]
    public async Task Exclusion_FollowsTheTermTargetSetting()
    {
        // 除外の当て先も設定に従う。
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync([TestDatabase.Entry(@"C:\work\memo.txt")]);

        // パスも見る既定では、フォルダ名の一致で除外される。
        Assert.Empty(await SearchAsync(db, Query(terms: ["memo", "-work"])));

        // 表示名だけなら残る。
        Assert.Single(await SearchAsync(
            db, Query(target: TermTarget.NameOnly, terms: ["memo", "-work"])));
    }

    // ---- 検索語の当て先----

    [Fact]
    public async Task NameOnly_IgnoresMatchesInThePath()
    {
        // 設定「ファイル名だけではなくフルパスも検索対象にする」を外した状態。
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\projects\readme.md"),        // パスにだけ一致
            TestDatabase.Entry(@"C:\other\project-plan.txt"),    // 表示名に一致
        ]);

        var results = await SearchAsync(db, Query(target: TermTarget.NameOnly, terms: "project"));

        Assert.Equal(@"C:\other\project-plan.txt", Assert.Single(results).TargetPath);
    }

    [Fact]
    public async Task NameAndPath_IsTheDefaultAndKeepsPathMatches()
    {
        // 要件「通常検索は、ファイル名と対象パスを対象とする」。既定はこちら。
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\projects\readme.md"),
            TestDatabase.Entry(@"C:\other\project-plan.txt"),
        ]);

        Assert.Equal(2, (await SearchAsync(db, Query(terms: "project"))).Count);
        Assert.Equal(TermTarget.NameAndPath, SearchQuery.Empty.Target);
    }

    [Fact]
    public async Task NameOnly_DoesNotAffectTheOtherFilters()
    {
        // 変えるのは検索語の当て先だけ。種別・拡張子・日付・存在状態には影響しない。
        await using var db = TestDatabase.CreateWithSchema();
        var day = new DateTimeOffset(2026, 8, 9, 12, 0, 0, TimeSpan.FromHours(9));

        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\予算.xlsx", lastUsedAt: day),
            TestDatabase.Entry(@"C:\a\予算.docx", lastUsedAt: day),
            TestDatabase.Entry(@"C:\予算\会議.xlsx", lastUsedAt: day),
        ]);

        var results = await SearchAsync(
            db,
            Query(extension: "xlsx", from: new DateOnly(2026, 8, 9), to: new DateOnly(2026, 8, 9),
                target: TermTarget.NameOnly, terms: "予算"));

        // 拡張子と日付は効いたまま、パス一致（C:\予算\会議.xlsx）だけが落ちる。
        Assert.Equal(@"C:\a\予算.xlsx", Assert.Single(results).TargetPath);
    }

    [Fact]
    public async Task NameOnly_StillMatchesEveryTermWithAnd()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\2026-予算-会議.xlsx"),
            TestDatabase.Entry(@"C:\会議\2026-予算.xlsx"),
        ]);

        var results = await SearchAsync(db, Query(target: TermTarget.NameOnly, terms: ["予算", "会議"]));

        Assert.Equal(@"C:\a\2026-予算-会議.xlsx", Assert.Single(results).TargetPath);
    }

    // ---- 存在状態による絞り込み----

    [Fact]
    public async Task Missing_IsExcludedByDefault()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\alive.txt"),
            TestDatabase.Entry(@"C:\a\gone.txt", linkState: LinkState.Missing),
        ]);

        var results = await SearchAsync(db, Query());

        Assert.Equal(@"C:\a\alive.txt", Assert.Single(results).TargetPath);
    }

    [Fact]
    public async Task Missing_IsExcludedFromTheInitialListing()
    {
        // 検索語なし・コマンドなしの初期表示にも適用する。
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync([TestDatabase.Entry(@"C:\a\gone.txt", linkState: LinkState.Missing)]);

        Assert.Empty(await SearchAsync(db, SearchQuery.Empty));
    }

    [Fact]
    public async Task Exists_And_Unknown_AreBothVisible()
    {
        // 除外するのは Missing だけ。Exists を「確認済みのものだけ出す」条件にしない。
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\unknown.txt", linkState: LinkState.Unknown),
            TestDatabase.Entry(@"C:\a\exists.txt", linkState: LinkState.Exists),
        ]);

        Assert.Equal(2, (await SearchAsync(db, Query())).Count);
    }

    [Fact]
    public async Task MissingOnly_ReturnsOnlyMissing()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\alive.txt"),
            TestDatabase.Entry(@"C:\a\exists.txt", linkState: LinkState.Exists),
            TestDatabase.Entry(@"C:\a\gone.txt", linkState: LinkState.Missing),
        ]);

        var results = await SearchAsync(db, Query(linkState: LinkStateFilter.MissingOnly));

        Assert.Equal(@"C:\a\gone.txt", Assert.Single(results).TargetPath);
    }

    [Fact]
    public async Task MissingOnly_IsCombinedWithTheOtherConditions()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var day = new DateTimeOffset(2026, 8, 9, 12, 0, 0, TimeSpan.FromHours(9));

        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\予算.xlsx", lastUsedAt: day, linkState: LinkState.Missing),
            TestDatabase.Entry(@"C:\a\予算.docx", lastUsedAt: day, linkState: LinkState.Missing),
            TestDatabase.Entry(@"C:\a\会議.xlsx", lastUsedAt: day, linkState: LinkState.Missing),
            TestDatabase.Entry(@"C:\a\予算-生存.xlsx", lastUsedAt: day),
        ]);

        var results = await SearchAsync(
            db,
            Query(extension: "xlsx", from: new DateOnly(2026, 8, 9), to: new DateOnly(2026, 8, 9),
                linkState: LinkStateFilter.MissingOnly, terms: "予算"));

        Assert.Equal(@"C:\a\予算.xlsx", Assert.Single(results).TargetPath);
    }

    [Fact]
    public async Task MixedStatesForOneTargetPath_AppearInBothSearches()
    {
        // 既知の挙動。伝播が効いていれば通常は起きず、
        // CSV インポートで状態のばらばらな行を持ち込んだ場合にだけ生じる。
        await using var db = TestDatabase.CreateWithSchema();
        var newest = TestDatabase.BaseTime;

        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\memo.txt", lastUsedAt: newest.AddDays(-1),
                shortcutCreatedAt: newest.AddDays(-1), linkState: LinkState.Missing),
            TestDatabase.Entry(@"C:\a\memo.txt", lastUsedAt: newest,
                shortcutCreatedAt: newest, linkState: LinkState.Unknown),
        ]);

        Assert.Single(await SearchAsync(db, Query()));
        Assert.Single(await SearchAsync(db, Query(linkState: LinkStateFilter.MissingOnly)));
    }

    [Fact]
    public async Task ExcludingMissing_KeepsDisplayColumnsFromTheNewestRemainingRecord()
    {
        // 絞り込みを HAVING へ集約として持ち込むと、MIN/MAX が 2 つになって
        // ベアカラムの保証が壊れ、表示名が別の行から来る。WHERE で落としている限り壊れない。
        await using var db = TestDatabase.CreateWithSchema();
        var newest = TestDatabase.BaseTime;

        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\memo.txt", lastUsedAt: newest.AddDays(-2),
                shortcutCreatedAt: newest.AddDays(-2), displayName: "いちばん古い"),
            TestDatabase.Entry(@"C:\a\memo.txt", lastUsedAt: newest.AddDays(-1),
                shortcutCreatedAt: newest.AddDays(-1), displayName: "残るうち新しい"),
            TestDatabase.Entry(@"C:\a\memo.txt", lastUsedAt: newest,
                shortcutCreatedAt: newest, displayName: "消えた最新", linkState: LinkState.Missing),
        ]);

        var item = Assert.Single(await SearchAsync(db, Query()));

        Assert.Equal("残るうち新しい", item.DisplayName);
        Assert.Equal(newest.AddDays(-1), item.LastUsedAt);
        Assert.Equal(2, item.SourceCount);
    }
}
