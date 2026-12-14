using Spellbook.Core.Domain;
using Spellbook.Core.Search;
using Xunit;

namespace Spellbook.Data.Tests;

/// <summary>キーセットページングのテスト。</summary>
public sealed class PagingTests
{
    private static readonly SearchQuery All = SearchQuery.Empty;

    private static SearchCursor CursorOf(SearchResultItem item) =>
        new(item.LastUsedAt, item.TargetPathKey);

    [Fact]
    public async Task FirstTenThenTwenty_HasNoDuplicatesOrGaps()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var entries = Enumerable.Range(0, 45)
            .Select(i => TestDatabase.Entry($@"C:\a\{i:D3}.txt", lastUsedAt: TestDatabase.BaseTime.AddMinutes(-i)))
            .ToArray();
        await db.Repository.UpsertAsync(entries);

        var seen = new List<string>();

        var page = await db.Repository.SearchAsync(All, null, SearchSqlBuilder.FirstPageSize);
        seen.AddRange(page.Select(r => r.TargetPath));
        Assert.Equal(SearchSqlBuilder.FirstPageSize, page.Count);

        while (page.Count > 0)
        {
            page = await db.Repository.SearchAsync(All, CursorOf(page[^1]), SearchSqlBuilder.NextPageSize);
            seen.AddRange(page.Select(r => r.TargetPath));
        }

        Assert.Equal(entries.Length, seen.Count);
        Assert.Equal(entries.Length, seen.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(entries.Select(e => e.TargetPath).Order(StringComparer.Ordinal), seen.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Paging_KeepsGlobalOrder()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
            [.. Enumerable.Range(0, 25)
                .Select(i => TestDatabase.Entry($@"C:\a\{i:D3}.txt", lastUsedAt: TestDatabase.BaseTime.AddMinutes(-i)))]);

        var paged = new List<SearchResultItem>();
        var page = await db.Repository.SearchAsync(All, null, SearchSqlBuilder.FirstPageSize);
        while (page.Count > 0)
        {
            paged.AddRange(page);
            page = await db.Repository.SearchAsync(All, CursorOf(page[^1]), SearchSqlBuilder.NextPageSize);
        }

        var allAtOnce = await db.Repository.SearchAsync(All, null, 1000);

        Assert.Equal(allAtOnce.Select(r => r.TargetPath), paged.Select(r => r.TargetPath));
    }

    [Fact]
    public async Task RecordsAddedDuringPaging_DoNotCauseDuplicatesOrLoss()
    {
        // 同期でレコードが増えても、既に読んだ範囲は動かない。
        await using var db = TestDatabase.CreateWithSchema();
        var original = Enumerable.Range(0, 30)
            .Select(i => TestDatabase.Entry($@"C:\a\{i:D3}.txt", lastUsedAt: TestDatabase.BaseTime.AddMinutes(-i)))
            .ToArray();
        await db.Repository.UpsertAsync(original);

        var seen = new List<string>();
        var page = await db.Repository.SearchAsync(All, null, SearchSqlBuilder.FirstPageSize);
        seen.AddRange(page.Select(r => r.TargetPath));

        // 1 ページ目を読んだ後に、最新の日時で新しいレコードが増える。
        await db.Repository.UpsertAsync(
            [.. Enumerable.Range(0, 5)
                .Select(i => TestDatabase.Entry($@"C:\b\{i:D3}.txt", lastUsedAt: TestDatabase.BaseTime.AddMinutes(10)))]);

        while (page.Count > 0)
        {
            page = await db.Repository.SearchAsync(All, CursorOf(page[^1]), SearchSqlBuilder.NextPageSize);
            seen.AddRange(page.Select(r => r.TargetPath));
        }

        // 重複しないこと。カーソルより新しい行は次ページに現れない。
        Assert.Equal(seen.Count, seen.Distinct(StringComparer.Ordinal).Count());

        // 既存の 30 件は 1 件も欠けないこと。
        Assert.All(original, e => Assert.Contains(e.TargetPath, seen));
    }

    [Fact]
    public async Task Cursor_BreaksTiesByTargetPathKey()
    {
        // 日時が全件同値でも、target_path_key の昇順で確実に前へ進む。
        await using var db = TestDatabase.CreateWithSchema();
        var entries = Enumerable.Range(0, 25)
            .Select(i => TestDatabase.Entry($@"C:\a\{i:D3}.txt"))
            .ToArray();
        await db.Repository.UpsertAsync(entries);

        var seen = new List<string>();
        var page = await db.Repository.SearchAsync(All, null, SearchSqlBuilder.FirstPageSize);
        while (page.Count > 0)
        {
            seen.AddRange(page.Select(r => r.TargetPath));
            page = await db.Repository.SearchAsync(All, CursorOf(page[^1]), SearchSqlBuilder.NextPageSize);
        }

        Assert.Equal(entries.Length, seen.Count);
        Assert.Equal(entries.Length, seen.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task LastPage_IsEmptyNotPartialLoop()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync([TestDatabase.Entry(@"C:\a\only.txt")]);

        var first = await db.Repository.SearchAsync(All, null, SearchSqlBuilder.FirstPageSize);
        var second = await db.Repository.SearchAsync(All, CursorOf(first[^1]), SearchSqlBuilder.NextPageSize);

        Assert.Single(first);
        Assert.Empty(second);
    }
}
