using Spellbook.Core.Domain;
using Xunit;

namespace Spellbook.Data.Tests;

/// <summary>詳細パネルが使う 1 対象分の取得。</summary>
public sealed class TargetDetailTests
{
    private const string Target = @"C:\Users\taro\Documents\議事録.docx";

    [Fact]
    public async Task GetDetail_ReturnsNullWhenTheTargetIsUnknown()
    {
        await using var db = TestDatabase.CreateWithSchema();

        Assert.Null(await db.Repository.GetDetailAsync(@"c:\nowhere\missing.txt"));
    }

    [Fact]
    public async Task GetDetail_TakesTheLatestRecordForDisplay()
    {
        // 一覧の 1 行が表示に使う行と同じものを選ぶ。食い違うと利用者が混乱する。
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(Target, lastUsedAt: TestDatabase.BaseTime, shortcutCreatedAt: TestDatabase.BaseTime),
            TestDatabase.Entry(
                Target,
                lastUsedAt: TestDatabase.BaseTime.AddDays(2),
                shortcutCreatedAt: TestDatabase.BaseTime.AddDays(2)),
            TestDatabase.Entry(
                Target,
                lastUsedAt: TestDatabase.BaseTime.AddDays(1),
                shortcutCreatedAt: TestDatabase.BaseTime.AddDays(1)),
        ]);

        var detail = await db.Repository.GetDetailAsync(Target.ToLowerInvariant());

        Assert.NotNull(detail);
        Assert.Equal(TestDatabase.BaseTime.AddDays(2), detail.Latest.LastUsedAt);
        Assert.Equal(3, detail.TotalShortcutCount);
        Assert.Equal(TestDatabase.BaseTime, detail.OldestUsedAt);
        Assert.Equal(0, detail.HiddenShortcutCount);
    }

    [Fact]
    public async Task GetDetail_OrdersShortcutsNewestFirst()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(Target, lastUsedAt: TestDatabase.BaseTime, shortcutCreatedAt: TestDatabase.BaseTime),
            TestDatabase.Entry(
                Target,
                lastUsedAt: TestDatabase.BaseTime.AddDays(1),
                shortcutCreatedAt: TestDatabase.BaseTime.AddDays(1)),
        ]);

        var detail = await db.Repository.GetDetailAsync(Target.ToLowerInvariant());

        Assert.NotNull(detail);
        Assert.Equal(
            [TestDatabase.BaseTime.AddDays(1), TestDatabase.BaseTime],
            detail.RecentShortcuts.Select(s => s.LastUsedAt));
    }

    [Fact]
    public async Task GetDetail_CapsTheListButCountsEverything()
    {
        // 同じ対象パスは 1 日 1 件ずつ増え続けるため、並べる件数に上限を置く。
        await using var db = TestDatabase.CreateWithSchema();

        var entries = Enumerable.Range(0, TargetDetail.ShortcutLimit + 5)
            .Select(i => TestDatabase.Entry(
                Target,
                lastUsedAt: TestDatabase.BaseTime.AddDays(i),
                shortcutCreatedAt: TestDatabase.BaseTime.AddDays(i)))
            .ToArray();

        await db.Repository.UpsertAsync(entries);

        var detail = await db.Repository.GetDetailAsync(Target.ToLowerInvariant());

        Assert.NotNull(detail);
        Assert.Equal(TargetDetail.ShortcutLimit, detail.RecentShortcuts.Count);
        Assert.Equal(TargetDetail.ShortcutLimit + 5, detail.TotalShortcutCount);
        Assert.Equal(5, detail.HiddenShortcutCount);

        // 省くのは古い方。最古の日時は総数から導く。
        Assert.Equal(TestDatabase.BaseTime, detail.OldestUsedAt);
        Assert.Equal(
            TestDatabase.BaseTime.AddDays(TargetDetail.ShortcutLimit + 4),
            detail.RecentShortcuts[0].LastUsedAt);
    }

    [Fact]
    public async Task GetDetail_IgnoresOtherTargets()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(Target),
            TestDatabase.Entry(@"C:\Users\taro\Documents\別のファイル.docx"),
        ]);

        var detail = await db.Repository.GetDetailAsync(Target.ToLowerInvariant());

        Assert.NotNull(detail);
        Assert.Equal(1, detail.TotalShortcutCount);
        Assert.Equal(Target, detail.Latest.TargetPath);
    }

    [Fact]
    public async Task GetDetail_ReturnsMissingRecordsToo()
    {
        // 既定の検索からは外れるが、詳細は見られる必要がある。
        // Missing だと分かるのは、この値を出しているため。
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync([TestDatabase.Entry(Target, linkState: LinkState.Missing)]);

        var detail = await db.Repository.GetDetailAsync(Target.ToLowerInvariant());

        Assert.NotNull(detail);
        Assert.Equal(LinkState.Missing, detail.Latest.LinkState);
    }
}
