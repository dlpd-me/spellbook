using System.Diagnostics;
using System.Globalization;
using Spellbook.Core.Domain;
using Spellbook.Core.Search;
using Xunit;
using Xunit.Abstractions;

namespace Spellbook.Data.Tests;

/// <summary>
/// 1 万件に対する検索の性能テスト。
/// </summary>
/// <remarks>
/// <para>
/// 目標は 100 ms。CI マシンの性能は実機と異なるため、**既定の閾値は目標の 2 倍**に緩め、
/// 回帰の検出用と位置づける。目標値そのものの判定は手動計測で行う。
/// </para>
/// <para>
/// 閾値は環境変数 <c>SPELLBOOK_SEARCH_BUDGET_MS</c> で上書きできる。
/// </para>
/// <para>
/// **一括実行では走らせない。** テストプロジェクト 4 つを同時に動かすと CPU と I/O を奪い合い、
/// 計測値が単独実行の数倍まで伸びて閾値を割る。<c>Category=Performance</c> の Trait を付けてあり、
/// 通常の実行は <c>--filter "Category!=Performance"</c> で除外する。
/// </para>
/// </remarks>
[Collection(nameof(SearchPerformanceTests))]
[Trait("Category", "Performance")]
public sealed class SearchPerformanceTests
{
    /// <summary>性能目標。</summary>
    private const int TargetMilliseconds = 100;

    /// <summary>シードの件数。</summary>
    private const int SeedCount = 10_000;

    private readonly ITestOutputHelper _output;

    public SearchPerformanceTests(ITestOutputHelper output) => _output = output;

    private static int Budget =>
        int.TryParse(
            Environment.GetEnvironmentVariable("SPELLBOOK_SEARCH_BUDGET_MS"),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var value)
            ? value
            : TargetMilliseconds * 2;

    /// <summary>検索語 1 つ。パーサが作るのと同じ LIKE パターンにする。</summary>
    private static SearchTerm Term(string text) =>
        new(Core.Text.TextNormalizer.ToSearchPattern(text, expandWildcards: true));

    public static TheoryData<string, SearchQuery> Cases => new()
    {
        // P-1 検索語なし・コマンドなし（初期表示相当）
        { "P-1 条件なし", SearchQuery.Empty },

        // P-2 検索語あり
        { "P-2 検索語あり", new SearchQuery(TargetKindFilter.Any, null, null, null, [Term("report")]) },

        // P-3 コマンド併用
        {
            "P-3 /type + /d",
            new SearchQuery(
                TargetKindFilter.Any,
                "txt",
                new DateOnly(2026, 7, 1),
                new DateOnly(2026, 8, 9),
                [Term("report")])
        },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task FirstPage_IsWithinBudget(string label, SearchQuery query)
    {
        await using var db = await SeedAsync();

        var elapsed = await MeasureAsync(() =>
            db.Repository.SearchAsync(query, null, SearchSqlBuilder.FirstPageSize));

        Report(label + " 1 ページ目", elapsed);
        Assert.True(elapsed < Budget, $"{label}: {elapsed} ms（閾値 {Budget} ms）");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task LaterPages_AreWithinBudget(string label, SearchQuery query)
    {
        // P-4。ページングも HAVING で絞るためページごとに全走査になる。
        await using var db = await SeedAsync();

        var first = await db.Repository.SearchAsync(query, null, SearchSqlBuilder.FirstPageSize);
        Assert.NotEmpty(first);

        var cursor = new SearchCursor(first[^1].LastUsedAt, first[^1].TargetPathKey);
        var elapsed = await MeasureAsync(() =>
            db.Repository.SearchAsync(query, cursor, SearchSqlBuilder.NextPageSize));

        Report(label + " 2 ページ目", elapsed);
        Assert.True(elapsed < Budget, $"{label} 2 ページ目: {elapsed} ms（閾値 {Budget} ms）");
    }

    [Fact]
    public async Task DeepPaging_StaysWithinBudget()
    {
        await using var db = await SeedAsync();

        var cursor = default(SearchCursor);
        var page = await db.Repository.SearchAsync(SearchQuery.Empty, null, SearchSqlBuilder.FirstPageSize);
        var worst = 0L;

        // 先頭から 20 ページ分たどり、いずれのページも閾値内であること。
        for (var i = 0; i < 20 && page.Count > 0; i++)
        {
            cursor = new SearchCursor(page[^1].LastUsedAt, page[^1].TargetPathKey);

            var stopwatch = Stopwatch.StartNew();
            page = await db.Repository.SearchAsync(SearchQuery.Empty, cursor, SearchSqlBuilder.NextPageSize);
            stopwatch.Stop();

            worst = Math.Max(worst, stopwatch.ElapsedMilliseconds);
        }

        Report("P-4 20 ページ目まで（最悪値）", worst);
        Assert.True(worst < Budget, $"深いページ: {worst} ms（閾値 {Budget} ms）");
    }

    private async Task<long> MeasureAsync(Func<Task> action)
    {
        // 1 回目は JIT とページキャッシュの影響が大きいので捨てる。
        await action();

        var best = long.MaxValue;
        for (var i = 0; i < 3; i++)
        {
            var stopwatch = Stopwatch.StartNew();
            await action();
            stopwatch.Stop();
            best = Math.Min(best, stopwatch.ElapsedMilliseconds);
        }

        return best;
    }

    private void Report(string label, long elapsed) =>
        _output.WriteLine($"{label,-32} {elapsed,5} ms （目標 {TargetMilliseconds} ms / 閾値 {Budget} ms）");

    private static async Task<TestDatabase> SeedAsync()
    {
        var db = TestDatabase.CreateWithSchema();

        var extensions = new[] { "txt", "docx", "xlsx", "pdf", "md" };
        var entries = new List<RecentEntry>(SeedCount);
        for (var i = 0; i < SeedCount; i++)
        {
            var extension = extensions[i % extensions.Length];
            var name = i % 3 == 0 ? $"report-{i:D5}" : $"memo-{i:D5}";

            entries.Add(TestDatabase.Entry(
                $@"C:\Users\taro\Documents\dir{i % 50:D2}\{name}.{extension}",
                lastUsedAt: TestDatabase.BaseTime.AddMinutes(-i)));
        }

        await db.Repository.UpsertAsync(entries);
        return db;
    }
}
