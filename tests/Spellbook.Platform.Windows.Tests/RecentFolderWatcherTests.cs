using System.Collections.Concurrent;
using Spellbook.Platform.Windows.Sync;
using Spellbook.Tests.Shared;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>監視とコアレスのテスト。</summary>
/// <remarks>
/// <para>
/// **実時間の待ちで合否を決めない。** 監視は <see cref="ManualTimeProvider"/> の時計で動かし、
/// まとめ窓の経過は <see cref="ManualTimeProvider.Advance"/> でだけ作る。実時間の
/// <c>Task.Delay</c> で窓の経過を期待すると、テストプロジェクトの並行実行で CPU を
/// 奪われたときに落ちる。
/// </para>
/// <para>
/// OS からのイベント到着だけは実時間の待ちになる。到着の判定には「番人」を使う。
/// 検証したい操作のあとに <c>.lnk</c> を 1 つ置き、それがキューに載るまで待つ。
/// <see cref="FileSystemWatcher"/> はイベントを発生順に配るため、番人が載った時点で
/// それより前の操作のイベントもすべて載っている。時計は止まったままなので、
/// ここで何秒待っても窓は進まず、待ち時間の長短は結果を変えない。
/// </para>
/// </remarks>
public sealed class RecentFolderWatcherTests
{
    /// <summary>イベントが 1 つも届かないときに諦めるまで。合否はこの長さで変わらない。</summary>
    private static readonly TimeSpan ArrivalBudget = TimeSpan.FromSeconds(30);

    /// <summary>まとめ窓を確実に越える進め方。フラッシュ間隔より広く取る。</summary>
    private static readonly TimeSpan PastTheWindow =
        RecentFolderWatcher.CoalesceWindow + TimeSpan.FromMilliseconds(200);

    /// <summary>番人の名前を一意にするための連番。同名を置き直すと前回の残りと区別できない。</summary>
    private static int _sentinelSequence;

    private sealed class Recorder
    {
        public ConcurrentBag<string> Paths { get; } = [];

        public int CountOf(string path) =>
            Paths.Count(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));

        /// <summary>番人を除いた通知。番人自身は必ず 1 件通知されるため。</summary>
        public IReadOnlyList<string> Except(string sentinel) =>
            [.. Paths.Where(p => !string.Equals(p, sentinel, StringComparison.OrdinalIgnoreCase))];
    }

    private static (RecentFolderWatcher Watcher, Recorder Recorder, ManualTimeProvider Time) StartWatching(
        TestRecentFolder folder)
    {
        var time = new ManualTimeProvider();
        var recorder = new Recorder();
        var watcher = new RecentFolderWatcher(folder.Path, time);
        watcher.ShortcutChanged += path => recorder.Paths.Add(path);
        watcher.Start();

        return (watcher, recorder, time);
    }

    /// <summary>番人を置く。これ以前の操作のイベントは、番人より先に届く。</summary>
    private static string DropSentinel(TestRecentFolder folder) =>
        folder.CopyFixture("Text.txt", $"zz-sentinel-{Interlocked.Increment(ref _sentinelSequence)}");

    /// <summary>番人がキューに載るまで待つ。時計は止まっているので窓は進まない。</summary>
    private static async Task WaitForArrivalAsync(RecentFolderWatcher watcher, string sentinel)
    {
        var deadline = DateTime.UtcNow + ArrivalBudget;

        while (!watcher.PendingPathsForTesting.Contains(sentinel, StringComparer.OrdinalIgnoreCase))
        {
            Assert.True(
                DateTime.UtcNow < deadline,
                $"監視イベントが {ArrivalBudget.TotalSeconds} 秒たっても届かない: {sentinel}");

            await Task.Delay(10);
        }
    }

    /// <summary>
    /// 直前までの操作のイベントが出そろうのを待ってから、まとめ窓の分だけ時計を進める。
    /// 戻り値は番人のパス（通知の集計から除くために使う）。
    /// </summary>
    private static async Task<string> SettleAsync(
        TestRecentFolder folder, RecentFolderWatcher watcher, ManualTimeProvider time)
    {
        var sentinel = DropSentinel(folder);
        await WaitForArrivalAsync(watcher, sentinel);

        time.Advance(PastTheWindow);
        return sentinel;
    }

    [Fact]
    public async Task CreatedShortcut_IsNotified()
    {
        using var folder = TestRecentFolder.Create();
        var (watcher, recorder, time) = StartWatching(folder);
        using var _ = watcher;

        var path = folder.CopyFixture("Text.txt");
        await SettleAsync(folder, watcher, time);

        Assert.Equal(1, recorder.CountOf(path));
    }

    [Fact]
    public async Task ChangedShortcut_IsNotified()
    {
        using var folder = TestRecentFolder.Create();
        var path = folder.CopyFixture("Text.txt");

        var (watcher, recorder, time) = StartWatching(folder);
        using var _ = watcher;

        File.SetLastWriteTime(path, DateTime.Now.AddMinutes(1));
        await SettleAsync(folder, watcher, time);

        Assert.Equal(1, recorder.CountOf(path));
    }

    [Fact]
    public async Task RenameFromTemporaryName_IsNotified()
    {
        // Filter を指定していると、この経路のイベントが落ちる。
        using var folder = TestRecentFolder.Create();
        var (watcher, recorder, time) = StartWatching(folder);
        using var _ = watcher;

        var temporary = folder.CopyFixture("Text.txt", "tmp1234");
        var renamed = Path.Combine(folder.Path, "Renamed.lnk");
        File.Move(temporary, renamed);

        await SettleAsync(folder, watcher, time);

        Assert.True(recorder.CountOf(renamed) >= 1, "一時ファイル名からのリネームを取りこぼしている。");
    }

    [Fact]
    public async Task NonShortcutFiles_AreIgnored()
    {
        using var folder = TestRecentFolder.Create();
        var (watcher, recorder, time) = StartWatching(folder);
        using var _ = watcher;

        folder.WriteFile("notes.txt");
        folder.WriteFile("data.json");
        var sentinel = await SettleAsync(folder, watcher, time);

        Assert.Empty(recorder.Except(sentinel));
    }

    [Fact]
    public async Task Deletion_DoesNotNotify()
    {
        // ショートカットが削除されても DB レコードは削除しないため、検知もしない。
        using var folder = TestRecentFolder.Create();
        var path = folder.CopyFixture("Text.txt");

        var (watcher, recorder, time) = StartWatching(folder);
        using var _ = watcher;

        File.Delete(path);
        var sentinel = await SettleAsync(folder, watcher, time);

        Assert.Empty(recorder.Except(sentinel));
    }

    [Fact]
    public async Task RepeatedChanges_AreCoalescedIntoOne()
    {
        // 同一パスの連続イベントは 500 ms の窓でまとめる。
        using var folder = TestRecentFolder.Create();
        var path = folder.CopyFixture("Text.txt");

        var (watcher, recorder, time) = StartWatching(folder);
        using var _ = watcher;

        for (var i = 0; i < 5; i++)
        {
            File.SetLastWriteTime(path, DateTime.Now.AddMinutes(i + 1));

            // 別々のイベントとして記録させるための間隔。時計は止めたままなので窓は進まない。
            await Task.Delay(40);
        }

        // 番人が載るまで時計を進めない。5 回分は必ず同じ窓の中に収まる。
        var sentinel = DropSentinel(folder);
        await WaitForArrivalAsync(watcher, sentinel);

        Assert.Empty(recorder.Paths);

        time.Advance(PastTheWindow);

        Assert.Equal(1, recorder.CountOf(path));
    }

    [Fact]
    public async Task ChangesOutsideTheWindow_AreNotifiedSeparately()
    {
        using var folder = TestRecentFolder.Create();
        var path = folder.CopyFixture("Text.txt");

        var (watcher, recorder, time) = StartWatching(folder);
        using var _ = watcher;

        File.SetLastWriteTime(path, DateTime.Now.AddMinutes(1));
        await SettleAsync(folder, watcher, time);

        Assert.Equal(1, recorder.CountOf(path));

        File.SetLastWriteTime(path, DateTime.Now.AddMinutes(2));
        await SettleAsync(folder, watcher, time);

        Assert.Equal(2, recorder.CountOf(path));
    }

    [Fact]
    public async Task MultipleShortcuts_AreNotifiedIndependently()
    {
        using var folder = TestRecentFolder.Create();
        var (watcher, recorder, time) = StartWatching(folder);
        using var _ = watcher;

        var first = folder.CopyFixture("Text.txt");
        var second = folder.CopyFixture("Word.docx");
        await SettleAsync(folder, watcher, time);

        Assert.Equal(1, recorder.CountOf(first));
        Assert.Equal(1, recorder.CountOf(second));
    }

    [Fact]
    public void Watcher_DoesNotSetFilter()
    {
        // 回帰テスト。Filter を設定すると
        // 一時ファイル名からのリネーム経路を取りこぼす。
        using var folder = TestRecentFolder.Create();
        using var watcher = new RecentFolderWatcher(folder.Path);
        watcher.Start();

        var field = typeof(RecentFolderWatcher)
            .GetField("_watcher", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var inner = (FileSystemWatcher)field!.GetValue(watcher)!;

        Assert.Equal("*", inner.Filter);
        Assert.False(inner.IncludeSubdirectories);
    }

    [Fact]
    public void Stop_ThenStart_Works()
    {
        using var folder = TestRecentFolder.Create();
        using var watcher = new RecentFolderWatcher(folder.Path);

        watcher.Start();
        Assert.True(watcher.IsWatching);

        watcher.Stop();
        Assert.False(watcher.IsWatching);

        watcher.Start();
        Assert.True(watcher.IsWatching);
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        using var folder = TestRecentFolder.Create();
        var watcher = new RecentFolderWatcher(folder.Path);
        watcher.Start();

        watcher.Dispose();
        watcher.Dispose();
    }
}
