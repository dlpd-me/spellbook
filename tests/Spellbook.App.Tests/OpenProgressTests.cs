using System.Diagnostics;
using Spellbook.App.ViewModels;
using Spellbook.Core.Domain;
using Spellbook.Core.Folders;
using Spellbook.Platform.Windows.Apps;
using Spellbook.Platform.Windows.Folders;
using Spellbook.Platform.Windows.Shell;
using Spellbook.Tests.Shared;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>
/// 「開く」の待機表示と連打の無視。
/// </summary>
public sealed class OpenProgressTests
{
    private sealed class StubProbe : ITargetExistenceProbe
    {
        public ExistenceResult Check(string targetPath, TargetKind kind) => ExistenceResult.Exists;
    }

    /// <summary>
    /// 起動を止めておける <see cref="IProcessStarter"/>。
    /// </summary>
    /// <remarks>
    /// **実時間で待たない**。門を開けるまで <c>Start</c> が返らない形にして、
    /// 「待機中」の状態を確定させる。
    /// </remarks>
    private sealed class GatedStarter : IProcessStarter
    {
        private readonly ManualResetEventSlim _gate = new(initialState: true);

        public int Calls { get; private set; }

        public void Close() => _gate.Reset();

        public void Open() => _gate.Set();

        public void Start(ProcessStartInfo startInfo)
        {
            Calls++;
            _gate.Wait();
        }
    }

    private sealed record Context(
        MainViewModel ViewModel,
        FakeRepository Repository,
        GatedStarter Starter,
        ManualTimeProvider Time);

    private static Context Create()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\work\doc\memo.txt", @"C:\work\doc\plan.txt");

        var starter = new GatedStarter();
        var time = new ManualTimeProvider();

        var viewModel = new MainViewModel(
            repository,
            new ShellLauncher(new StubProbe(), starter),
            time,
            logger: null,
            inspector: new FakeTargetInspector());

        return new Context(viewModel, repository, starter, time);
    }

    private static async Task<Context> ReadyAsync()
    {
        var context = Create();
        await context.ViewModel.SearchAsync();
        context.ViewModel.SelectedIndex = 0;
        return context;
    }

    // ---- 待機の表示----

    [Fact]
    public async Task Progress_IsNotShownWhenTheOpenFinishesWithinTheGrace()
    {
        var context = await ReadyAsync();
        var seen = false;
        context.ViewModel.PropertyChanged += (_, e) =>
            seen |= e.PropertyName == nameof(MainViewModel.IsOpenProgressVisible)
                && context.ViewModel.IsOpenProgressVisible;

        // 時計を進めないので猶予は経過しない。
        var result = await context.ViewModel.OpenSelectedAsync(OpenMode.DefaultApplication);

        Assert.True(result?.Succeeded);
        Assert.False(seen);
        Assert.False(context.ViewModel.IsOpenProgressVisible);
    }

    [Fact]
    public async Task Progress_AppearsOnlyAfterTheGrace()
    {
        var context = await ReadyAsync();
        context.Starter.Close();

        var open = context.ViewModel.OpenSelectedAsync(OpenMode.DefaultApplication);

        // 押した瞬間に抑止は立つが、表示はまだ出さない。
        Assert.True(context.ViewModel.IsOpenInProgress);
        Assert.False(context.ViewModel.IsOpenProgressVisible);

        context.Time.Advance(MainViewModel.OpenProgressDelay);
        await WaitForAsync(() => context.ViewModel.IsOpenProgressVisible);

        context.Starter.Open();
        await open;

        // 終わったら両方とも下りる。
        Assert.False(context.ViewModel.IsOpenProgressVisible);
        Assert.False(context.ViewModel.IsOpenInProgress);
    }

    [Fact]
    public async Task Progress_ClearsAfterAFailure()
    {
        var context = await ReadyAsync();
        context.Repository.Seed(@"C:\work\doc\memo.txt");
        await context.ViewModel.SearchAsync();
        context.ViewModel.SelectedIndex = 0;

        // 存在しない対象で失敗させる。
        var failing = new MainViewModel(
            context.Repository,
            new ShellLauncher(new MissingProbe(), context.Starter),
            context.Time,
            logger: null,
            inspector: new FakeTargetInspector());

        await failing.SearchAsync();
        failing.SelectedIndex = 0;

        var result = await failing.OpenSelectedAsync(OpenMode.DefaultApplication);

        Assert.False(result?.Succeeded);
        Assert.False(failing.IsOpenProgressVisible);
        Assert.False(failing.IsOpenInProgress);
    }

    private sealed class MissingProbe : ITargetExistenceProbe
    {
        public ExistenceResult Check(string targetPath, TargetKind kind) => ExistenceResult.Missing;
    }

    // ---- アプリが応答待ちのとき----

    [Fact]
    public async Task Open_SucceedsWhenTheOpenedAppTakesTheForegroundWhileTheShellIsBusy()
    {
        // Excel がパスワードを尋ねている間は ShellExecuteEx が返らない。
        var context = await ReadyAsync();
        context.Starter.Close();

        var hidden = 0;
        context.ViewModel.HideRequested += () => hidden++;

        var open = context.ViewModel.OpenSelectedAsync(OpenMode.DefaultApplication);
        await WaitForAsync(() => context.Starter.Calls == 1);

        // Excel のダイアログが前面を取った。
        context.ViewModel.NotifyDeactivatedDuringOpen();
        var result = await open;

        // **返りを待たずに成功とし、画面を閉じる。**
        Assert.True(result?.Succeeded);
        Assert.Equal(1, hidden);

        // シェルが返るまでは次を受け付けない。同じファイルが 2 度開かれる。
        Assert.Null(await context.ViewModel.OpenSelectedAsync(OpenMode.DefaultApplication));
        Assert.Equal(1, context.Starter.Calls);

        // ダイアログが閉じてシェルが返ったら、また開ける。
        context.Starter.Open();

        OperationResult? second = null;
        for (var i = 0; i < 500 && second is null; i++)
        {
            second = await context.ViewModel.OpenSelectedAsync(OpenMode.DefaultApplication);
            if (second is null)
            {
                await Task.Delay(10);
            }
        }

        Assert.True(second?.Succeeded);
        Assert.Equal(2, context.Starter.Calls);
    }

    [Fact]
    public async Task Open_KeepsWaitingForTheShellWhenNothingTakesTheForeground()
    {
        // **時間では打ち切らない。**ネットワーク上の対象ではシェルの返りに数秒かかるのが
        // 普通で、打ち切ると開けたかどうか分からないまま画面を閉じてしまう。
        var context = await ReadyAsync();
        context.Starter.Close();

        var open = context.ViewModel.OpenSelectedAsync(OpenMode.DefaultApplication);
        await WaitForAsync(() => context.Starter.Calls == 1);

        context.Time.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(50);
        Assert.False(open.IsCompleted);
        Assert.True(context.ViewModel.IsOpenInProgress);

        context.Starter.Open();
        Assert.True((await open)?.Succeeded);
    }

    [Fact]
    public async Task Open_IgnoresLosingTheForegroundDuringTheExistenceCheck()
    {
        // シェルへ渡す前に前面が動いたのは利用者の操作で、開いた先のアプリではない。
        var probe = new GatedProbe();
        var context = Create();
        var viewModel = new MainViewModel(
            context.Repository,
            new ShellLauncher(probe, context.Starter),
            context.Time,
            logger: null,
            inspector: new FakeTargetInspector());

        await viewModel.SearchAsync();
        viewModel.SelectedIndex = 0;
        context.Starter.Close();

        var open = viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);
        await WaitForAsync(() => probe.Calls == 1);

        viewModel.NotifyDeactivatedDuringOpen();
        probe.Open();
        await WaitForAsync(() => context.Starter.Calls == 1);

        await Task.Delay(50);
        Assert.False(open.IsCompleted);

        context.Starter.Open();
        Assert.True((await open)?.Succeeded);
    }

    [Fact]
    public async Task LateFailure_IsShownTheNextTimeTheWindowAppears()
    {
        // 前面を取られて閉じた後に、シェルが失敗を返した（利用者が他を押した場合など）。
        // **次に画面を出したときに理由を出す**（利用者指示）。
        var starter = new FailingGatedStarter();
        var context = Create();
        var viewModel = new MainViewModel(
            context.Repository,
            new ShellLauncher(new StubProbe(), starter),
            context.Time,
            logger: null,
            inspector: new FakeTargetInspector());

        await viewModel.SearchAsync();
        viewModel.SelectedIndex = 0;
        viewModel.NotifyShown();

        var open = viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);
        await WaitForAsync(() => starter.Calls == 1);

        viewModel.NotifyDeactivatedDuringOpen();
        Assert.True((await open)?.Succeeded);
        viewModel.NotifyHidden();

        // 閉じている間に失敗が返る。まだ出さない（見る人がいない）。
        starter.Open();
        await viewModel.LateOpenForTesting;
        Assert.Null(viewModel.StatusMessage);

        // 次に出したら理由が出る。
        await viewModel.PrepareForShowAsync();
        viewModel.NotifyShown();
        Assert.Equal(MainViewStatus.OpenFailed, viewModel.Status);
        Assert.Contains("memo.txt", viewModel.StatusMessage);

        // 一度出したら取り置きは消える。
        viewModel.NotifyHidden();
        await viewModel.PrepareForShowAsync();
        viewModel.NotifyShown();
        Assert.NotEqual(MainViewStatus.OpenFailed, viewModel.Status);
    }

    [Fact]
    public async Task LateFailure_IsShownAtOnceWhenTheWindowIsAlreadyBack()
    {
        var starter = new FailingGatedStarter();
        var context = Create();
        var viewModel = new MainViewModel(
            context.Repository,
            new ShellLauncher(new StubProbe(), starter),
            context.Time,
            logger: null,
            inspector: new FakeTargetInspector());

        await viewModel.SearchAsync();
        viewModel.SelectedIndex = 0;
        viewModel.NotifyShown();

        var open = viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);
        await WaitForAsync(() => starter.Calls == 1);
        viewModel.NotifyDeactivatedDuringOpen();
        await open;
        viewModel.NotifyHidden();

        // シェルが返る前に画面を出し直した。
        await viewModel.PrepareForShowAsync();
        viewModel.NotifyShown();

        starter.Open();
        await viewModel.LateOpenForTesting;
        Assert.Equal(MainViewStatus.OpenFailed, viewModel.Status);
        Assert.Contains("memo.txt", viewModel.StatusMessage);
    }

    /// <summary>門を開けるとアクセス拒否で失敗する <see cref="IProcessStarter"/>。</summary>
    private sealed class FailingGatedStarter : IProcessStarter
    {
        private readonly ManualResetEventSlim _gate = new(initialState: false);

        public int Calls { get; private set; }

        public void Open() => _gate.Set();

        public void Start(ProcessStartInfo startInfo)
        {
            Calls++;
            _gate.Wait();
            throw new System.ComponentModel.Win32Exception(5);
        }
    }

    private sealed class GatedProbe : ITargetExistenceProbe
    {
        private readonly ManualResetEventSlim _gate = new(initialState: false);

        public int Calls { get; private set; }

        public void Open() => _gate.Set();

        public ExistenceResult Check(string targetPath, TargetKind kind)
        {
            Calls++;
            _gate.Wait();
            return ExistenceResult.Exists;
        }
    }

    // ---- 連打の無視----

    [Fact]
    public async Task SecondOpen_IsIgnoredWhileTheFirstIsRunning()
    {
        var context = await ReadyAsync();
        context.Starter.Close();

        var first = context.ViewModel.OpenSelectedAsync(OpenMode.DefaultApplication);
        Assert.True(context.ViewModel.IsOpenInProgress);

        // 待たされた利用者が叩き直した。
        Assert.Null(await context.ViewModel.OpenSelectedAsync(OpenMode.DefaultApplication));
        Assert.Null(await context.ViewModel.OpenAtAsync(1));

        context.Starter.Open();
        Assert.True((await first)?.Succeeded);

        // **シェルを 2 度呼んでいない。**呼ぶと同じファイルが何枚も開く。
        Assert.Equal(1, context.Starter.Calls);
    }

    [Fact]
    public async Task SelectionAndEscape_StillWorkWhileWaiting()
    {
        var context = await ReadyAsync();
        context.Starter.Close();

        var open = context.ViewModel.OpenSelectedAsync(OpenMode.DefaultApplication);

        // 待っているあいだに「やっぱりやめる」「隣を選び直す」ができないと困る。
        context.ViewModel.MoveSelection(1);
        Assert.Equal(1, context.ViewModel.SelectedIndex);
        Assert.Equal(EscapeAction.CloseWindow, context.ViewModel.HandleEscape());

        context.Starter.Open();
        await open;
    }

    [Fact]
    public async Task OpenSelected_ReturnsNullWithoutASelection()
    {
        var context = Create();
        context.Repository.Seed();
        await context.ViewModel.SearchAsync();

        Assert.Null(await context.ViewModel.OpenSelectedAsync(OpenMode.DefaultApplication));
        Assert.Equal(0, context.Starter.Calls);
    }

    // ---- フォルダパネルとアプリ起動も同じ守りを持つ----

    [Fact]
    public async Task FolderPanel_IgnoresTheSecondOpen()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\work\doc\memo.txt");

        var enumerator = new SingleLevelEnumerator(
            @"C:\work\doc",
            FolderEntry.Create(@"C:\work\doc\memo.txt", TargetKind.File, DateTimeOffset.UnixEpoch));

        var starter = new GatedStarter();
        var viewModel = new MainViewModel(
            repository,
            new ShellLauncher(new StubProbe(), starter),
            new ManualTimeProvider(),
            logger: null,
            inspector: new FakeTargetInspector(),
            folderEnumerator: enumerator);

        await viewModel.SearchAsync();
        viewModel.SelectedIndex = 0;
        await viewModel.OpenFolderPanelAsync();

        // 「..」は置かないので 0 = memo.txt
        viewModel.SelectedIndex = 0;
        starter.Close();

        var first = viewModel.ActivateFolderRowAsync();
        Assert.Null(await viewModel.ActivateFolderRowAsync());
        Assert.Null(await viewModel.OpenFolderRowInExplorerAsync());

        starter.Open();
        Assert.True((await first)?.Succeeded);
        Assert.Equal(1, starter.Calls);
    }

    private sealed class SingleLevelEnumerator(string path, params FolderEntry[] entries) : IFolderEnumerator
    {
        public Task<FolderEnumerationResult> EnumerateAsync(
            string requested,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                string.Equals(requested, path, StringComparison.OrdinalIgnoreCase)
                    ? FolderEnumerationResult.Success(entries)
                    : FolderEnumerationResult.Success([]));
    }

    [Fact]
    public async Task AppLauncher_IgnoresTheSecondLaunch()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\work\doc\memo.txt");

        var apps = new FakeAppEntryRepository();
        apps.Seed([AppEntry.Create("notepad.exe", "メモ帳", @"C:\Windows\notepad.exe", DateTimeOffset.UnixEpoch)]);

        var starter = new GatedStarter();
        var viewModel = new MainViewModel(
            repository,
            new ShellLauncher(new StubProbe(), starter),
            new ManualTimeProvider(),
            logger: null,
            inspector: new FakeTargetInspector(),
            appEntries: apps,
            appLauncher: new AppLauncher(starter));

        await viewModel.OpenLauncherAsync();
        starter.Close();

        var first = viewModel.LaunchSelectedAppAsync();
        Assert.Null(await viewModel.LaunchSelectedAppAsync());

        starter.Open();
        Assert.True((await first)?.Succeeded);
        Assert.Equal(1, starter.Calls);
    }

    /// <summary>
    /// 条件が満たされるまで待つ。
    /// </summary>
    /// <remarks>
    /// 猶予の経過は手で作るが、その後の継続が走るのはスレッドプール。固定時間の
    /// <c>Task.Delay</c> で待つと CPU を奪われたときに落ちるため、条件で待ち合わせる。
    /// </remarks>
    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("待機の表示が立ちませんでした。");
            }

            await Task.Delay(10);
        }
    }
}
