using Spellbook.Core.Domain;
using Spellbook.Core.Time;
using Xunit;

namespace Spellbook.Data.Tests;

/// <summary>upsert のテスト。</summary>
public sealed class UpsertTests
{
    [Fact]
    public async Task SameIdentity_IsUpdatedNotInserted()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.Repository.UpsertAsync([TestDatabase.Entry()]);
        await db.Repository.UpsertAsync([TestDatabase.Entry()]);

        Assert.Equal(1, await db.Repository.CountAsync());
    }

    [Fact]
    public async Task DifferentShortcutCreatedDate_BecomesSeparateRecord()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.Repository.UpsertAsync([TestDatabase.Entry(shortcutCreatedAt: TestDatabase.BaseTime)]);
        await db.Repository.UpsertAsync([TestDatabase.Entry(shortcutCreatedAt: TestDatabase.BaseTime.AddDays(1))]);

        Assert.Equal(2, await db.Repository.CountAsync());
    }

    [Fact]
    public async Task IdentityIgnoresCaseOfTargetPath()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.Repository.UpsertAsync([TestDatabase.Entry(@"C:\Users\taro\Memo.txt")]);
        await db.Repository.UpsertAsync([TestDatabase.Entry(@"c:\users\TARO\MEMO.TXT")]);

        Assert.Equal(1, await db.Repository.CountAsync());
    }

    [Fact]
    public async Task LastUsedAt_DoesNotGoBackwards()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var newer = TestDatabase.BaseTime;
        var older = TestDatabase.BaseTime.AddHours(-5);

        await db.Repository.UpsertAsync([TestDatabase.Entry(lastUsedAt: newer)]);
        await db.Repository.UpsertAsync([TestDatabase.Entry(lastUsedAt: older)]);

        var stored = await FindAsync(db);
        Assert.Equal(newer, stored.LastUsedAt);
    }

    [Fact]
    public async Task LastUsedDate_StaysConsistentWithLastUsedAt()
    {
        // last_used_at を MAX で守るなら last_used_date も歩調を合わせる。
        // 02:223 の SQL をそのまま写すとここが壊れる。
        await using var db = TestDatabase.CreateWithSchema();
        var newer = TestDatabase.BaseTime;                 // 2026-08-09
        var older = TestDatabase.BaseTime.AddDays(-3);      // 2026-08-06

        await db.Repository.UpsertAsync([TestDatabase.Entry(lastUsedAt: newer)]);
        await db.Repository.UpsertAsync([TestDatabase.Entry(lastUsedAt: older)]);

        var stored = await FindAsync(db);

        Assert.Equal(newer, stored.LastUsedAt);
        Assert.Equal(Timestamps.ToDateKey(newer), stored.LastUsedDate);
        Assert.Equal(Timestamps.ToDateKey(stored.LastUsedAt), stored.LastUsedDate);
    }

    [Fact]
    public async Task LastUsedDate_AdvancesWhenNewerArrives()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var older = TestDatabase.BaseTime;
        var newer = TestDatabase.BaseTime.AddDays(2);

        await db.Repository.UpsertAsync([TestDatabase.Entry(lastUsedAt: older)]);
        await db.Repository.UpsertAsync([TestDatabase.Entry(lastUsedAt: newer)]);

        var stored = await FindAsync(db);

        Assert.Equal(newer, stored.LastUsedAt);
        Assert.Equal(Timestamps.ToDateKey(newer), stored.LastUsedDate);
    }

    [Fact]
    public async Task ShortcutCreatedAt_IsNotOverwritten()
    {
        // 一意キーの元になる値のため更新しない。
        await using var db = TestDatabase.CreateWithSchema();
        var created = TestDatabase.BaseTime;

        await db.Repository.UpsertAsync([TestDatabase.Entry(shortcutCreatedAt: created)]);

        // 同じ日付のまま時刻だけ違う値で更新しても、格納済みの値が残ること。
        var sameDayDifferentTime = created.AddHours(5);
        await db.Repository.UpsertAsync([TestDatabase.Entry(shortcutCreatedAt: sameDayDifferentTime)]);

        var stored = await FindAsync(db);
        Assert.Equal(created, stored.ShortcutCreatedAt);
    }

    [Fact]
    public async Task LinkState_IsPreservedOnUpdate()
    {
        // 同期は link_state を持ち越す。唯一の例外が下の「Missing の解除」。
        await using var db = TestDatabase.CreateWithSchema();

        await db.Repository.UpsertAsync([TestDatabase.Entry()]);
        await db.Repository.UpdateLinkStateAsync(TestDatabase.Entry().TargetPathKey, LinkState.Exists);
        await db.Repository.UpsertAsync([TestDatabase.Entry()]);

        var stored = await FindAsync(db);
        Assert.Equal(LinkState.Exists, stored.LinkState);
    }

    // ---- Missing の解除----

    [Fact]
    public async Task Missing_IsClearedWhenLastUsedAtAdvances()
    {
        // .lnk が書き換わった＝その対象を開けた、と読む。存在確認はしない。
        await using var db = TestDatabase.CreateWithSchema();
        var first = TestDatabase.BaseTime;

        await db.Repository.UpsertAsync([TestDatabase.Entry(lastUsedAt: first)]);
        await db.Repository.UpdateLinkStateAsync(TestDatabase.Entry().TargetPathKey, LinkState.Missing);

        await db.Repository.UpsertAsync([TestDatabase.Entry(lastUsedAt: first.AddHours(1))]);

        var stored = await FindAsync(db);
        Assert.Equal(LinkState.Unknown, stored.LinkState);
    }

    [Theory]
    [InlineData(0)]     // 同じ日時。再使用の証拠にならない
    [InlineData(-5)]    // 古い日時。順序が前後して届いただけ
    public async Task Missing_IsKeptWhenLastUsedAtDoesNotAdvance(int hours)
    {
        await using var db = TestDatabase.CreateWithSchema();
        var first = TestDatabase.BaseTime;

        await db.Repository.UpsertAsync([TestDatabase.Entry(lastUsedAt: first)]);
        await db.Repository.UpdateLinkStateAsync(TestDatabase.Entry().TargetPathKey, LinkState.Missing);

        await db.Repository.UpsertAsync([TestDatabase.Entry(lastUsedAt: first.AddHours(hours))]);

        var stored = await FindAsync(db);
        Assert.Equal(LinkState.Missing, stored.LinkState);
    }

    [Fact]
    public async Task Exists_IsNotDowngradedWhenLastUsedAtAdvances()
    {
        // 解除するのは Missing だけ。Exists を Unknown へ落とさない。
        await using var db = TestDatabase.CreateWithSchema();
        var first = TestDatabase.BaseTime;

        await db.Repository.UpsertAsync([TestDatabase.Entry(lastUsedAt: first)]);
        await db.Repository.UpdateLinkStateAsync(TestDatabase.Entry().TargetPathKey, LinkState.Exists);

        await db.Repository.UpsertAsync([TestDatabase.Entry(lastUsedAt: first.AddHours(1))]);

        var stored = await FindAsync(db);
        Assert.Equal(LinkState.Exists, stored.LinkState);
    }

    [Fact]
    public async Task NewRecord_StartsFromTheEntryLinkState()
    {
        // 解除の CASE は競合時だけに効く。新規行は渡した値がそのまま入る。
        await using var db = TestDatabase.CreateWithSchema();

        await db.Repository.UpsertAsync([TestDatabase.Entry(linkState: LinkState.Missing)]);

        Assert.Equal(LinkState.Missing, (await FindAsync(db)).LinkState);
    }

    // ---- 同じ対象パスへの伝播----

    [Fact]
    public async Task UpdateLinkState_AppliesToEveryRecordWithTheSameTargetPath()
    {
        // 1 件だけ更新すると、別日のレコードが Unknown のまま既定の検索に残る。
        await using var db = TestDatabase.CreateWithSchema();
        var day = TestDatabase.BaseTime;
        var path = @"C:\a\memo.txt";

        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(path, lastUsedAt: day.AddDays(-2), shortcutCreatedAt: day.AddDays(-2)),
            TestDatabase.Entry(path, lastUsedAt: day.AddDays(-1), shortcutCreatedAt: day.AddDays(-1)),
            TestDatabase.Entry(path, lastUsedAt: day, shortcutCreatedAt: day),
        ]);

        await db.Repository.UpdateLinkStateAsync(TestDatabase.Entry(path).TargetPathKey, LinkState.Missing);

        var states = new List<LinkState>();
        await foreach (var entry in db.Repository.EnumerateAllAsync())
        {
            states.Add(entry.LinkState);
        }

        Assert.Equal(3, states.Count);
        Assert.All(states, state => Assert.Equal(LinkState.Missing, state));
    }

    [Fact]
    public async Task UpdateLinkState_DoesNotTouchOtherTargetPaths()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\gone.txt"),
            TestDatabase.Entry(@"C:\a\alive.txt"),
        ]);

        await db.Repository.UpdateLinkStateAsync(
            TestDatabase.Entry(@"C:\a\gone.txt").TargetPathKey, LinkState.Missing);

        var alive = await db.Repository.FindAsync(
            TestDatabase.Entry(@"C:\a\alive.txt").ShortcutCreatedDate,
            TestDatabase.Entry(@"C:\a\alive.txt").TargetPathKey);

        Assert.Equal(LinkState.Unknown, alive!.LinkState);
    }

    [Fact]
    public async Task OtherColumns_AreOverwritten()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.Repository.UpsertAsync([TestDatabase.Entry(displayName: "旧い名前")]);
        await db.Repository.UpsertAsync([TestDatabase.Entry(displayName: "新しい名前")]);

        var stored = await FindAsync(db);
        Assert.Equal("新しい名前", stored.DisplayName);
    }

    [Fact]
    public async Task NullTimestamps_RoundTrip()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var entry = TestDatabase.Entry() with
        {
            LinkCreatedAt = null,
            LinkModifiedAt = TestDatabase.BaseTime,
            LinkAccessedAt = null,
        };

        await db.Repository.UpsertAsync([entry]);

        var stored = await FindAsync(db);
        Assert.Null(stored.LinkCreatedAt);
        Assert.Equal(TestDatabase.BaseTime, stored.LinkModifiedAt);
        Assert.Null(stored.LinkAccessedAt);
    }

    [Fact]
    public async Task Entry_RoundTripsThroughDatabase()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var entry = TestDatabase.Entry() with
        {
            LinkDescription = "説明",
            LinkWorkingDirectory = @"C:\work",
            LinkArguments = "--flag",
            LinkHotkey = 0x0641,
            IconIndex = 3,
        };

        await db.Repository.UpsertAsync([entry]);

        Assert.Equal(entry, await FindAsync(db));
    }

    [Fact]
    public async Task BatchLargerThanCommitSize_IsWritten()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var entries = Enumerable.Range(0, (SqliteRecentEntryRepository.CommitBatchSize * 2) + 1)
            .Select(i => TestDatabase.Entry($@"C:\a\{i}.txt"))
            .ToArray();

        var written = await db.Repository.UpsertAsync(entries);

        Assert.Equal(entries.Length, written);
        Assert.Equal(entries.Length, await db.Repository.CountAsync());
    }

    [Fact]
    public async Task EmptyBatch_IsNoop()
    {
        await using var db = TestDatabase.CreateWithSchema();

        Assert.Equal(0, await db.Repository.UpsertAsync([]));
    }

    private static async Task<RecentEntry> FindAsync(TestDatabase db)
    {
        var reference = TestDatabase.Entry();
        var found = await db.Repository.FindAsync(reference.ShortcutCreatedDate, reference.TargetPathKey);
        return found ?? throw new InvalidOperationException("レコードが見つからない。");
    }
}
