using Spellbook.Platform.Windows.Sync;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>同期の統括・リカバリ・読み取り専用モードのテスト。</summary>
/// <remarks>
/// **実時間の固定待ちで合否を決めない。** 監視イベントの反映は非同期に起きるため、
/// 「一定時間たてば終わっているはず」と期待すると、テストプロジェクトの並行実行で
/// CPU を奪われたときに落ちる。期待する状態になるまで待つ。
/// 「起きないこと」の確認には、あとから別のショートカットを置いてその反映を待つ。
/// <see cref="FileSystemWatcher"/> はイベントを発生順に配るため、そこまで届いていれば
/// 手前の操作の分も処理し終えている。
/// </remarks>
public sealed class SyncCoordinatorTests
{
    /// <summary>反映が 1 つも起きないときに諦めるまで。合否はこの長さで変わらない。</summary>
    private static readonly TimeSpan ArrivalBudget = TimeSpan.FromSeconds(30);

    /// <summary>期待する件数まで反映されるのを待つ。</summary>
    private static async Task WaitForEntriesAsync(FakeRecentEntryRepository repository, int count)
    {
        var deadline = DateTime.UtcNow + ArrivalBudget;

        while (repository.Entries.Count < count)
        {
            Assert.True(
                DateTime.UtcNow < deadline,
                $"{count} 件の反映が {ArrivalBudget.TotalSeconds} 秒たっても起きない"
                    + $"（現在 {repository.Entries.Count} 件）。");

            await Task.Delay(20);
        }
    }

    private static SyncCoordinator Create(
        TestRecentFolder folder,
        FakeRecentEntryRepository repository,
        out RecentFolderWatcher watcher,
        bool readOnly = false)
    {
        watcher = new RecentFolderWatcher(folder.Path);
        return new SyncCoordinator(
            new RecentFolderScanner(folder.Path), watcher, repository, readOnly);
    }

    [Fact]
    public async Task Start_ReflectsExistingShortcuts()
    {
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("Text.txt");
        folder.CopyFixture("Word.docx");

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher);
        using var _ = watcher;

        await coordinator.StartAsync();

        Assert.Equal(2, repository.Entries.Count);
        Assert.Equal(1, coordinator.FullScanCount);
        Assert.Equal(2, coordinator.LastFullScanEntryCount);
    }

    [Fact]
    public async Task Start_ReportsWhetherItIsWatching()
    {
        // 「常駐しているのに反映されない」を切り分けるための目印。
        using var folder = TestRecentFolder.Create();

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher);
        using var _ = watcher;

        Assert.False(coordinator.IsWatching);

        await coordinator.StartAsync();

        Assert.True(coordinator.IsWatching);
    }

    [Fact]
    public async Task ReadOnlyMode_DoesNotWatch()
    {
        using var folder = TestRecentFolder.Create();

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher, readOnly: true);
        using var _ = watcher;

        await coordinator.StartAsync();

        Assert.False(coordinator.IsWatching);
    }

    [Fact]
    public async Task FullScan_RaisesEntriesChanged()
    {
        // 表示用の先読みをやり直す契機。
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("Text.txt");

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher);
        using var _ = watcher;

        var changed = 0;
        coordinator.EntriesChanged += () => Interlocked.Increment(ref changed);

        await coordinator.StartAsync();

        Assert.Equal(1, Volatile.Read(ref changed));
    }

    [Fact]
    public async Task EmptyFullScan_DoesNotRaiseEntriesChanged()
    {
        // 1 件も反映していないなら一覧は変わらない。先読みをやり直す意味がない。
        using var folder = TestRecentFolder.Create();

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher);
        using var _ = watcher;

        var changed = 0;
        coordinator.EntriesChanged += () => Interlocked.Increment(ref changed);

        await coordinator.StartAsync();

        Assert.Equal(0, Volatile.Read(ref changed));
    }

    [Fact]
    public async Task WatchedShortcut_RaisesEntriesChanged()
    {
        // 常駐中の主な更新経路。ここが鳴らないと、非表示のまま一覧が古くなる。
        using var folder = TestRecentFolder.Create();

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher);
        using var _ = watcher;

        await coordinator.StartAsync();

        var changed = 0;
        coordinator.EntriesChanged += () => Interlocked.Increment(ref changed);

        folder.CopyFixture("Text.txt");
        await WaitForEntriesAsync(repository, 1);

        Assert.True(Volatile.Read(ref changed) >= 1);
    }

    [Fact]
    public async Task Start_BeginsWatchingAfterTheFullScan()
    {
        using var folder = TestRecentFolder.Create();

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher);
        using var _ = watcher;

        await coordinator.StartAsync();
        Assert.True(watcher.IsWatching);

        folder.CopyFixture("Text.txt");
        await WaitForEntriesAsync(repository, 1);

        Assert.Single(repository.Entries);
    }

    [Fact]
    public async Task DeletedShortcut_KeepsItsRecord()
    {
        // 要件。ショートカットが削除されても DB レコードは削除しない。
        using var folder = TestRecentFolder.Create();
        var path = folder.CopyFixture("Text.txt");

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher);
        using var _ = watcher;

        await coordinator.StartAsync();
        var kept = Assert.Single(repository.Entries);

        File.Delete(path);

        // 削除そのものは通知されない。あとから置いた別のショートカットの反映を待つことで、
        // 削除を処理する機会が過ぎたことを確かめる。
        folder.CopyFixture("Word.docx");
        await WaitForEntriesAsync(repository, 2);

        // 監視でも、そのあとの全件走査でもレコードは消えない。
        Assert.Contains(repository.Entries, e => e.TargetPathKey == kept.TargetPathKey);

        await coordinator.RequestFullScanAsync(FullScanTrigger.WatcherError, force: true);
        Assert.Contains(repository.Entries, e => e.TargetPathKey == kept.TargetPathKey);
    }

    [Fact]
    public async Task UnreadableShortcut_DoesNotChangeTheDatabase()
    {
        using var folder = TestRecentFolder.Create();

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher);
        using var _ = watcher;

        await coordinator.StartAsync();

        folder.WriteBrokenShortcut("broken.lnk");

        // 壊れた 1 件を処理し終えたことを、あとから置いた読める 1 件の反映で確かめる。
        // 処理は直列なので、こちらが入った時点で壊れた側の再試行も終わっている。
        folder.CopyFixture("Text.txt");
        await WaitForEntriesAsync(repository, 1);

        // 読めた 1 件だけが入る。読み取り不可の 1 件は DB を変更しない。
        Assert.Single(repository.Entries);
    }

    [Fact]
    public async Task WatcherError_TriggersAFullScan()
    {
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("Text.txt");

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher);
        using var _ = watcher;

        await coordinator.StartAsync();
        Assert.Equal(1, coordinator.FullScanCount);

        // クールダウンを無視して要求すれば走る。
        Assert.True(await coordinator.RequestFullScanAsync(FullScanTrigger.WatcherError, force: true));
        Assert.Equal(2, coordinator.FullScanCount);
    }

    [Fact]
    public async Task RecoveryWithinCooldown_IsSkipped()
    {
        // 直前の全件走査から 30 秒以内なら見送る。
        using var folder = TestRecentFolder.Create();

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher);
        using var _ = watcher;

        await coordinator.StartAsync();
        Assert.Equal(1, coordinator.FullScanCount);

        Assert.False(await coordinator.RequestFullScanAsync(FullScanTrigger.WatcherError));
        Assert.False(await coordinator.RequestFullScanAsync(FullScanTrigger.PowerResume));
        Assert.False(await coordinator.RequestFullScanAsync(FullScanTrigger.SessionUnlock));

        Assert.Equal(1, coordinator.FullScanCount);
        Assert.False(coordinator.IsCooldownElapsed());
    }

    [Fact]
    public void RecoveryCooldown_IsThirtySeconds() =>
        Assert.Equal(TimeSpan.FromSeconds(30), SyncCoordinator.RecoveryCooldown);

    [Fact]
    public void WatcherRetryDelays_AreFiveFifteenSixty() =>
        Assert.Equal(
            [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60)],
            SyncCoordinator.WatcherRetryDelays);

    [Fact]
    public async Task WatcherStartFailure_DoesNotPreventTheFullScan()
    {
        // エラー時の縮退。監視を開始できなくても全件走査の結果で検索は続けられる。
        // 存在しないフォルダを渡すと FileSystemWatcher の生成が失敗する。
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("Text.txt");

        var missing = Path.Combine(folder.Path, "does-not-exist");
        using var watcher = new RecentFolderWatcher(missing);
        var repository = new FakeRecentEntryRepository();

        await using var coordinator = new SyncCoordinator(
            new RecentFolderScanner(folder.Path), watcher, repository);

        await coordinator.StartAsync();

        Assert.False(watcher.IsWatching);
        Assert.Equal(1, coordinator.FullScanCount);
        Assert.Single(repository.Entries);
    }

    // ---- 読み取り専用モード----

    [Fact]
    public async Task ReadOnly_DoesNotScan()
    {
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("Text.txt");

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher, readOnly: true);
        using var _ = watcher;

        await coordinator.StartAsync();

        Assert.True(coordinator.IsReadOnly);
        Assert.Equal(0, coordinator.FullScanCount);
        Assert.Empty(repository.Entries);
        Assert.Equal(0, repository.UpsertCallCount);
    }

    [Fact]
    public async Task ReadOnly_DoesNotWatch()
    {
        using var folder = TestRecentFolder.Create();

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher, readOnly: true);
        using var _ = watcher;

        await coordinator.StartAsync();

        // 監視を開始していないので、以降に置いたショートカットのイベントは発生しない。
        Assert.False(watcher.IsWatching);

        folder.CopyFixture("Text.txt");

        Assert.Empty(repository.Entries);
    }

    [Fact]
    public async Task ReadOnly_RejectsExplicitFullScanRequests()
    {
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("Text.txt");

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher, readOnly: true);
        using var _ = watcher;

        Assert.False(await coordinator.RequestFullScanAsync(FullScanTrigger.Startup, force: true));
        Assert.Empty(repository.Entries);
    }

    [Fact]
    public async Task FullScanCompleted_IsRaised()
    {
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("Text.txt");

        var repository = new FakeRecentEntryRepository();
        await using var coordinator = Create(folder, repository, out var watcher);
        using var _ = watcher;

        FullScanTrigger? trigger = null;
        var count = -1;
        coordinator.FullScanCompleted += (t, c) =>
        {
            trigger = t;
            count = c;
        };

        await coordinator.StartAsync();

        Assert.Equal(FullScanTrigger.Startup, trigger);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task DisposeAsync_IsIdempotent()
    {
        using var folder = TestRecentFolder.Create();
        var repository = new FakeRecentEntryRepository();
        var coordinator = Create(folder, repository, out var watcher);
        using var _ = watcher;

        await coordinator.StartAsync();
        await coordinator.DisposeAsync();
        await coordinator.DisposeAsync();
    }
}
