using System.Diagnostics;
using System.Globalization;
using Spellbook.Core.Tests.ShellLinks;
using Spellbook.Data;
using Spellbook.Data.Schema;
using Spellbook.Platform.Windows.Sync;
using Xunit;
using Xunit.Abstractions;

namespace Spellbook.App.Tests;

/// <summary>
/// 全件走査の性能テストを他のテストと同時に走らせないためのコレクション。
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class FullScanPerformanceCollection
{
    public const string Name = "FullScanPerformance";
}

/// <summary>
/// 起動時の全件走査の性能テスト。
/// </summary>
/// <remarks>
/// <para>
/// 目標は「`.lnk` 2,000 件の全件走査が 3 秒以内」。
/// 以前は手動計測（アプリを起動してログの差分を見る）としていたが、
/// 実際の Recent フォルダへ 2,000 件を置かずに済み、回帰も検出できるため自動化した。
/// 走査対象のフォルダは注入できる。
/// </para>
/// <para>
/// 測る区間は <see cref="SyncCoordinator"/> の全件走査そのもの
/// （列挙 → 読み取り → 解析 → 500 件ごとの upsert）。`.lnk` の生成と DB の作成は含めない。
/// </para>
/// <para>
/// このテストが App.Tests にあるのは、`Spellbook.Platform.Windows`（走査）と
/// `Spellbook.Data`（DB）の両方を参照できる唯一のテストプロジェクトだから。
/// </para>
/// <para>
/// 並列実行から外している。2,000 件の読み取りで CPU と I/O を占有するため、
/// 同時に走らせると自分の計測値が伸びるうえ、デバウンスを待つ ViewModel の
/// テスト（150 ms）を巻き添えで落とす。
/// </para>
/// <para>
/// <b>この閾値で目標の達成を判定しない。</b>
/// <c>DisableParallelization</c> が効くのはこのアセンブリの中だけで、
/// <c>dotnet test</c> がテストプロジェクト 4 つを同時に走らせる間は
/// 他のアセンブリ（特に 1 万件を積む検索の性能テスト）と I/O を奪い合う。
/// 実測では単独実行の約 8 倍まで伸びた。
/// 目標 3 秒に対する判定は、このテストだけを実行した値で行う。
/// </para>
/// <para>
/// そのため既定の閾値は目標の 4 倍とし、桁違いの劣化だけを捕まえる。
/// 環境変数 <c>SPELLBOOK_FULLSCAN_BUDGET_MS</c> で上書きできる。
/// </para>
/// <para>
/// **一括実行では走らせない。**<c>Category=Performance</c> の Trait を付けてあり、
/// 通常の実行は <c>--filter "Category!=Performance"</c> で除外する。
/// </para>
/// </remarks>
[Collection(FullScanPerformanceCollection.Name)]
[Trait("Category", "Performance")]
public sealed class FullScanPerformanceTests : IAsyncLifetime
{
    /// <summary>性能目標。</summary>
    private const int TargetMilliseconds = 3_000;

    /// <summary>生成する `.lnk` の件数。</summary>
    private const int ShortcutCount = 2_000;

    private readonly ITestOutputHelper _output;

    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "spellbook-fullscan-perf", Guid.NewGuid().ToString("N"));

    private string _recentFolder = null!;
    private SqliteConnectionFactory _factory = null!;
    private WriteQueue _writeQueue = null!;
    private SqliteRecentEntryRepository _repository = null!;

    public FullScanPerformanceTests(ITestOutputHelper output) => _output = output;

    private static int Budget =>
        int.TryParse(
            Environment.GetEnvironmentVariable("SPELLBOOK_FULLSCAN_BUDGET_MS"),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var value)
            ? value
            : TargetMilliseconds * 4;

    public Task InitializeAsync()
    {
        _recentFolder = Path.Combine(_directory, "Recent");
        Directory.CreateDirectory(_recentFolder);

        WriteShortcuts(_recentFolder, ShortcutCount);

        _factory = new SqliteConnectionFactory(Path.Combine(_directory, "recent.db"));
        using (var connection = _factory.CreateAndOpen())
        {
            SchemaMigrator.Migrate(connection);
        }

        _writeQueue = new WriteQueue(_factory);
        _repository = new SqliteRecentEntryRepository(_factory, _writeQueue);

        return Task.CompletedTask;
    }

    [Fact]
    public async Task FullScan_OfTwoThousandShortcuts_IsWithinBudget()
    {
        using var watcher = new RecentFolderWatcher(_recentFolder);
        await using var coordinator = new SyncCoordinator(
            new RecentFolderScanner(_recentFolder), watcher, _repository);

        var stopwatch = Stopwatch.StartNew();
        var ran = await coordinator.RequestFullScanAsync(FullScanTrigger.Startup, force: true);
        stopwatch.Stop();

        Assert.True(ran);
        Assert.Equal(ShortcutCount, coordinator.LastFullScanEntryCount);

        // 集約前の生レコードとして DB に載っていること。
        Assert.Equal(ShortcutCount, CountRows());

        var elapsed = stopwatch.ElapsedMilliseconds;
        _output.WriteLine(
            $"P-5 全件走査 {ShortcutCount} 件  {elapsed,5} ms （目標 {TargetMilliseconds} ms / 閾値 {Budget} ms）");

        Assert.True(elapsed < Budget, $"全件走査: {elapsed} ms（閾値 {Budget} ms）");
    }

    private long CountRows()
    {
        using var connection = _factory.CreateAndOpen();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM recent_entries;";
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>
    /// 対象パスが互いに異なる `.lnk` を書き出す。
    /// </summary>
    /// <remarks>
    /// 一意キーは（ショートカットの作成日, 対象パス）なので、対象パスを変えないと
    /// 2,000 件が 1 行へ集約されてしまい、upsert の実測にならない。
    /// 実体は作らない。走査は Target パスを解決せず存在確認もしないため。
    /// </remarks>
    private static void WriteShortcuts(string folder, int count)
    {
        var extensions = new[] { "txt", "docx", "xlsx", "pptx", "pdf", "md", "png", "zip" };
        var fileTime = (ulong)new DateTime(2026, 8, 9, 4, 12, 33, DateTimeKind.Utc).ToFileTimeUtc();

        for (var i = 0; i < count; i++)
        {
            // 10 件に 1 件はフォルダを対象にする（種別の混在を実環境へ寄せる）。
            var isDirectory = i % 10 == 0;
            var directory = $@"C:\Users\taro\Documents\dir{i % 50:D2}";

            var target = isDirectory
                ? $@"{directory}\folder{i:D5}"
                : $@"{directory}\item{i:D5}.{extensions[i % extensions.Length]}";

            var builder = new ShellLinkBinaryBuilder
            {
                TargetIdListSize = 32,
                LocalBasePath = target,
                IsDirectory = isDirectory,
                RelativePath = @"..\..\" + Path.GetFileName(target),
                WorkingDirectory = directory,
                CreationTime = fileTime,
                WriteTime = fileTime,
                AccessTime = fileTime,
            };

            File.WriteAllBytes(
                Path.Combine(folder, Path.GetFileName(target) + ".lnk"), builder.Build());
        }
    }

    public async Task DisposeAsync()
    {
        await _writeQueue.DisposeAsync();

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
