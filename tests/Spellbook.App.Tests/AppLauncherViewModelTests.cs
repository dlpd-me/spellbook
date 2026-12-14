using System.Diagnostics;
using Spellbook.App.ViewModels;
using Spellbook.Core.Domain;
using Spellbook.Core.Settings;
using Spellbook.Platform.Windows.Apps;
using Spellbook.Platform.Windows.Shell;
using Spellbook.Tests.Shared;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>
/// アプリランチャーの状態遷移。
/// </summary>
public sealed class AppLauncherViewModelTests
{
    private sealed class StubProbe : ITargetExistenceProbe
    {
        public ExistenceResult Check(string targetPath, TargetKind kind) => ExistenceResult.Exists;
    }

    private sealed class RecordingStarter : IProcessStarter
    {
        public List<ProcessStartInfo> Started { get; } = [];

        public Exception? ThrowOnStart { get; set; }

        public void Start(ProcessStartInfo startInfo)
        {
            Started.Add(startInfo);

            if (ThrowOnStart is not null)
            {
                throw ThrowOnStart;
            }
        }
    }

    private sealed class FakeScanner : IAppFolderScanner
    {
        public int Calls { get; private set; }

        public AppScanResult Result { get; set; } = AppScanResult.Success([]);

        public Task<AppScanResult> ScanAsync(
            IProgress<(int Scanned, int Total)>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            progress?.Report((0, 2));
            progress?.Report((2, 2));
            return Task.FromResult(Result);
        }
    }

    private static readonly DateTimeOffset SyncedAt =
        new(2026, 8, 19, 20, 0, 0, TimeSpan.FromHours(9));

    private static AppEntry Entry(string parsingName, string displayName, int launchCount = 0) =>
        AppEntry.Create(parsingName, displayName, string.Empty, SyncedAt) with { LaunchCount = launchCount };

    private sealed record Context(
        MainViewModel ViewModel,
        FakeRepository Repository,
        FakeAppEntryRepository Apps,
        FakeScanner Scanner,
        RecordingStarter Starter,
        ManualTimeProvider Time);

    private static Context Create(params AppEntry[] apps)
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");

        var appRepository = new FakeAppEntryRepository();
        if (apps.Length > 0)
        {
            appRepository.Seed(apps);
        }

        var scanner = new FakeScanner();
        var starter = new RecordingStarter();
        var time = new ManualTimeProvider();

        var viewModel = new MainViewModel(
            repository,
            new ShellLauncher(new StubProbe(), starter),
            time,
            logger: null,
            inspector: new FakeTargetInspector(),
            appEntries: appRepository,
            appScanner: scanner,
            appLauncher: new AppLauncher(starter));

        return new Context(viewModel, repository, appRepository, scanner, starter, time);
    }

    private static async Task<Context> OpenAsync(params AppEntry[] apps)
    {
        var context = Create(apps);
        await context.ViewModel.OpenLauncherAsync();
        return context;
    }

    // ---- 切り替え----

    [Fact]
    public async Task Launcher_OpensAndListsApps()
    {
        var context = await OpenAsync(Entry("a", "電卓"), Entry("b", "メモ帳"));

        Assert.True(context.ViewModel.IsLauncherOpen);
        Assert.Equal(2, context.ViewModel.AppResults.Count);
    }

    /// <summary>`/app` は入力欄に残さない。**`//` ではない**。</summary>
    [Fact]
    public async Task AppCommand_SwitchesAndClearsTheInput()
    {
        var context = Create(Entry("a", "電卓"));

        context.ViewModel.OnSearchTextChanged("/app");
        context.Time.Advance(MainViewModel.DebounceInterval);
        await context.ViewModel.PendingWorkForTesting;

        Assert.True(context.ViewModel.IsLauncherOpen);
        Assert.Equal(string.Empty, context.ViewModel.SearchText);
    }

    /// <summary>
    /// `/app` は入力欄に残さない。
    /// </summary>
    /// <remarks>
    /// 実機で切り替えのコマンドが残ったまま絞り込みに使われ、どのアプリにも一致しない不具合が出た
    /// （2026-08-20）。ViewModel 側が空にしていることをここで押さえ、表示側の追随は
    /// `MainWindow.SyncLauncher` が行う。
    /// </remarks>
    [Fact]
    public async Task AppCommand_LeavesNoFilterBehind()
    {
        var context = Create(Entry("a", "電卓"), Entry("b", "メモ帳"));

        context.ViewModel.OnSearchTextChanged("/app");
        context.Time.Advance(MainViewModel.DebounceInterval);
        await context.ViewModel.PendingWorkForTesting;

        Assert.Equal(string.Empty, context.ViewModel.SearchText);

        // 空の絞り込みで全件が出ていること。`/app` が残っていれば 0 件になる。
        Assert.Equal(2, context.ViewModel.AppResults.Count);

        // リポジトリへ渡った絞り込みも空であること。
        Assert.True(string.IsNullOrEmpty(context.Apps.Filters[^1]));
    }

    /// <summary>切り替え後の入力は絞り込み。コマンドとして解釈しない。</summary>
    [Fact]
    public async Task InLauncher_InputIsAFilterNotACommand()
    {
        var context = await OpenAsync(Entry("a", "電卓"), Entry("b", "/file という名前のアプリ"));

        context.ViewModel.OnSearchTextChanged("/file");
        context.Time.Advance(MainViewModel.DebounceInterval);
        await context.ViewModel.PendingWorkForTesting;

        // 種別の絞り込みにならず、表示名の部分一致で当たる。
        Assert.True(context.ViewModel.IsLauncherOpen);
        Assert.Equal("/file という名前のアプリ", Assert.Single(context.ViewModel.AppResults).DisplayName);
    }

    [Fact]
    public async Task Launcher_FiltersByDisplayName()
    {
        var context = await OpenAsync(Entry("a", "電卓"), Entry("b", "メモ帳"));

        context.ViewModel.OnSearchTextChanged("メモ");
        context.Time.Advance(MainViewModel.DebounceInterval);
        await context.ViewModel.PendingWorkForTesting;

        Assert.Equal("メモ帳", Assert.Single(context.ViewModel.AppResults).DisplayName);
    }

    [Fact]
    public async Task Launcher_ClosesAndClearsTheInput()
    {
        var context = await OpenAsync(Entry("a", "電卓"));

        Assert.True(context.ViewModel.CloseLauncher());
        await context.ViewModel.PendingWorkForTesting;

        Assert.False(context.ViewModel.IsLauncherOpen);
        Assert.Empty(context.ViewModel.AppResults);
        Assert.Equal(string.Empty, context.ViewModel.SearchText);
    }

    /// <summary>再表示の設定はランチャーの出入りに効かせない。</summary>
    [Fact]
    public async Task Launcher_IgnoresKeepSearchTextSetting()
    {
        var context = await OpenAsync(Entry("a", "電卓"));
        context.ViewModel.ApplyGeneralSettings(new GeneralSettings { KeepSearchTextOnReopen = true });

        context.ViewModel.OnSearchTextChanged("電");
        context.Time.Advance(MainViewModel.DebounceInterval);
        await context.ViewModel.PendingWorkForTesting;

        context.ViewModel.CloseLauncher();
        await context.ViewModel.PendingWorkForTesting;

        Assert.Equal(string.Empty, context.ViewModel.SearchText);
    }

    // ---- Esc の 4 段（要件）----

    /// <summary>
    /// **`Esc` ではモードを抜けない**。開いているものが無ければウィンドウを閉じる。
    /// モードが既定へ戻るのは次の再表示。
    /// </summary>
    [Fact]
    public async Task Escape_ClosesTheWindowInsteadOfLeavingTheLauncher()
    {
        var context = await OpenAsync(Entry("a", "電卓"));

        Assert.Equal(EscapeAction.CloseWindow, context.ViewModel.HandleEscape());

        Assert.True(context.ViewModel.IsLauncherOpen);
    }

    /// <summary>
    /// 段 2（キーワードの消去）はウィンドウを閉じるより上。
    /// 入力を持ったまま閉じると「消したはずの語で戻ってくる」ように見える。
    /// </summary>
    [Fact]
    public async Task Escape_ClearsTheFilterBeforeClosingTheWindow()
    {
        var context = await OpenAsync(Entry("a", "電卓"));
        context.ViewModel.ApplyGeneralSettings(new GeneralSettings { ClearSearchTextWithEscape = true });

        context.ViewModel.OnSearchTextChanged("電");
        context.Time.Advance(MainViewModel.DebounceInterval);
        await context.ViewModel.PendingWorkForTesting;

        Assert.Equal(EscapeAction.ClearedSearchText, context.ViewModel.HandleEscape());
        Assert.True(context.ViewModel.IsLauncherOpen);

        Assert.Equal(EscapeAction.CloseWindow, context.ViewModel.HandleEscape());
    }

    /// <summary>設定が無効なら、絞り込みがあっても 1 回で閉じる。</summary>
    [Fact]
    public async Task Escape_ClosesImmediatelyWhenClearingIsDisabled()
    {
        var context = await OpenAsync(Entry("a", "電卓"));

        context.ViewModel.OnSearchTextChanged("電");
        context.Time.Advance(MainViewModel.DebounceInterval);
        await context.ViewModel.PendingWorkForTesting;

        Assert.Equal(EscapeAction.CloseWindow, context.ViewModel.HandleEscape());
    }

    [Fact]
    public void Escape_ClosesTheWindowWhenNothingIsOpen()
    {
        var context = Create();

        Assert.Equal(EscapeAction.CloseWindow, context.ViewModel.HandleEscape());
    }

    // ---- 起動（要件）----

    [Fact]
    public async Task Launch_UsesTheParsingNameAndCountsUp()
    {
        var context = await OpenAsync(Entry("Chrome", "Google Chrome"));
        var hidden = false;
        context.ViewModel.HideRequested += () => hidden = true;

        var result = await context.ViewModel.LaunchSelectedAppAsync();

        Assert.True(result!.Succeeded);
        Assert.Equal(@"shell:AppsFolder\Chrome", Assert.Single(context.Starter.Started).FileName);
        Assert.True(hidden);
        Assert.Equal(1, context.Apps.LaunchCountOf("chrome"));
    }

    /// <summary>失敗したときは数えず、ウィンドウも閉じない。</summary>
    [Fact]
    public async Task Launch_DoesNotCountOrHideOnFailure()
    {
        var context = await OpenAsync(Entry("Chrome", "Google Chrome"));
        context.Starter.ThrowOnStart = new System.ComponentModel.Win32Exception(2);

        var hidden = false;
        context.ViewModel.HideRequested += () => hidden = true;

        var result = await context.ViewModel.LaunchSelectedAppAsync();

        Assert.False(result!.Succeeded);
        Assert.False(hidden);
        Assert.Equal(0, context.Apps.LaunchCountOf("chrome"));
        Assert.NotNull(context.ViewModel.StatusMessage);
    }

    [Fact]
    public async Task LaunchAt_OpensTheNthApp()
    {
        var context = await OpenAsync(
            Entry("a", "あ", launchCount: 3),
            Entry("b", "い", launchCount: 2),
            Entry("c", "う", launchCount: 1));

        await context.ViewModel.LaunchAppAtAsync(2);

        Assert.Equal(@"shell:AppsFolder\b", Assert.Single(context.Starter.Started).FileName);
        Assert.Equal(1, context.ViewModel.SelectedIndex);
    }

    [Fact]
    public async Task LaunchAt_DoesNothingBeyondTheList()
    {
        var context = await OpenAsync(Entry("a", "あ"));

        Assert.Null(await context.ViewModel.LaunchAppAtAsync(5));
        Assert.Empty(context.Starter.Started);
    }

    // ---- 走査----

    [Fact]
    public async Task Scan_ReplacesTheListOnSuccess()
    {
        var context = Create();
        context.Scanner.Result = AppScanResult.Success([Entry("a", "電卓"), Entry("b", "メモ帳")]);

        Assert.True(await context.ViewModel.ScanAppsAsync());

        Assert.Equal(AppScanStatus.Idle, context.ViewModel.AppScanStatus);
        Assert.True(context.ViewModel.HasCompletedAppScan);
        Assert.Equal(2, await context.Apps.CountAsync());
    }

    /// <summary>失敗したら DB を触らない。前回の一覧が残る。</summary>
    [Fact]
    public async Task Scan_KeepsThePreviousListOnFailure()
    {
        var context = Create(Entry("a", "電卓"));
        context.Scanner.Result = AppScanResult.Failure("列挙できません");

        Assert.False(await context.ViewModel.ScanAppsAsync());

        Assert.Equal(AppScanStatus.Failed, context.ViewModel.AppScanStatus);
        Assert.Equal(1, await context.Apps.CountAsync());
    }

    /// <summary>失敗は画面内に出す。</summary>
    [Fact]
    public async Task Scan_ReportsFailureInsideTheLauncher()
    {
        var context = await OpenAsync(Entry("a", "電卓"));
        context.Scanner.Result = AppScanResult.Failure("列挙できません");

        await context.ViewModel.ScanAppsAsync();

        Assert.Equal(Messages.AppScanFailure, context.ViewModel.StatusMessage);
    }

    /// <summary>重ねがけしない。</summary>
    [Fact]
    public async Task Scan_IsRejectedWhileRunning()
    {
        var context = Create();
        var first = context.ViewModel.ScanAppsAsync();

        // 1 本目が終わってから 2 本目を投げても、状態は Idle に戻っているので通る。
        await first;
        Assert.Equal(1, context.Scanner.Calls);

        Assert.True(await context.ViewModel.ScanAppsAsync());
        Assert.Equal(2, context.Scanner.Calls);
    }

    [Fact]
    public async Task Scan_IsSkippedInReadOnlyMode()
    {
        var context = Create();
        context.ViewModel.IsReadOnly = true;

        Assert.False(await context.ViewModel.ScanAppsAsync());
        Assert.Equal(0, context.Scanner.Calls);
    }

    // ---- 表示----

    /// <summary>走査が一度も完了していないときは「アプリがありません」と出さない。</summary>
    [Fact]
    public async Task NeverScanned_IsNotReportedAsEmpty()
    {
        var context = Create();

        await context.ViewModel.OpenLauncherAsync();

        Assert.False(context.ViewModel.HasCompletedAppScan);
        Assert.False(context.ViewModel.IsAppListEmpty);
    }

    /// <summary>走査が済んでいて 0 件のときだけ空と言う。</summary>
    [Fact]
    public async Task EmptyResult_IsReportedOnlyAfterAScan()
    {
        var context = await OpenAsync(Entry("a", "電卓"));

        context.ViewModel.OnSearchTextChanged("見つからない語");
        context.Time.Advance(MainViewModel.DebounceInterval);
        await context.ViewModel.PendingWorkForTesting;

        Assert.True(context.ViewModel.IsAppListEmpty);
    }

    [Theory]
    [InlineData(0, "未起動")]
    [InlineData(1, "起動 1 回")]
    [InlineData(42, "起動 42 回")]
    public void LaunchText_DistinguishesNeverLaunched(int count, string expected) =>
        Assert.Equal(expected, AppRow.LaunchTextOf(Entry("a", "あ", count)));

    /// <summary>パスの位置は空欄にしない。</summary>
    [Fact]
    public void LocationText_FallsBackToTheKind()
    {
        var withPath = AppEntry.Create("a", "あ", @"C:\Apps\a.exe", SyncedAt);
        var withoutPath = AppEntry.Create("b", "い", string.Empty, SyncedAt);

        Assert.Equal(@"C:\Apps\a.exe", AppRow.LocationTextOf(withPath));
        Assert.Equal(AppRow.NoPathText, AppRow.LocationTextOf(withoutPath));
    }

    // ---- 並び（要件）----

    [Fact]
    public async Task Order_IsLaunchCountThenDisplayName()
    {
        var context = await OpenAsync(
            Entry("a", "あ", launchCount: 0),
            Entry("b", "い", launchCount: 1),
            Entry("c", "う", launchCount: 2),
            Entry("d", "え", launchCount: 1));

        Assert.Equal(
            ["う", "い", "え", "あ"],
            context.ViewModel.AppResults.Select(e => e.DisplayName));
    }
}
