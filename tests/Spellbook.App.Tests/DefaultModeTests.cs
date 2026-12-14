using System.Diagnostics;
using Spellbook.App.ViewModels;
using Spellbook.Core.Domain;
using Spellbook.Core.Folders;
using Spellbook.Core.Settings;
using Spellbook.Platform.Windows.Apps;
using Spellbook.Platform.Windows.Folders;
using Spellbook.Platform.Windows.Shell;
using Spellbook.Tests.Shared;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>
/// 既定モードとモードの切り替え（要件「モードと既定モード」）。
/// </summary>
public sealed class DefaultModeTests
{
    private sealed class StubProbe : ITargetExistenceProbe
    {
        public ExistenceResult Check(string targetPath, TargetKind kind) => ExistenceResult.Exists;
    }

    private sealed class NullStarter : IProcessStarter
    {
        public void Start(ProcessStartInfo startInfo)
        {
        }
    }

    private sealed class StubFolderEnumerator : IFolderEnumerator
    {
        public Task<FolderEnumerationResult> EnumerateAsync(
            string path,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(FolderEnumerationResult.Success([]));
    }

    private sealed class FakeScanner : IAppFolderScanner
    {
        public Task<AppScanResult> ScanAsync(
            IProgress<(int Scanned, int Total)>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(AppScanResult.Success([]));
    }

    private static readonly DateTimeOffset SyncedAt =
        new(2026, 8, 27, 20, 0, 0, TimeSpan.FromHours(9));

    private sealed record Context(MainViewModel ViewModel, ManualTimeProvider Time);

    /// <summary>3 つのモードすべてに中身がある ViewModel を作る。</summary>
    private static Context Create(AppMode defaultMode = AppMode.RecentFiles)
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");

        var apps = new FakeAppEntryRepository();
        apps.Seed([AppEntry.Create("calc", "電卓", string.Empty, SyncedAt)]);

        var favorites = new FakeFavoriteRepository();
        favorites.Seed([FavoriteEntry.Create("予算表", @"C:\work\budget.xlsx", TargetKind.File)]);

        var starter = new NullStarter();
        var time = new ManualTimeProvider();

        var viewModel = new MainViewModel(
            repository,
            new ShellLauncher(new StubProbe(), starter),
            time,
            logger: null,
            inspector: new FakeTargetInspector(),
            appEntries: apps,
            appScanner: new FakeScanner(),
            appLauncher: new AppLauncher(starter),
            folderEnumerator: new StubFolderEnumerator(),
            favorites: favorites);

        viewModel.ApplyGeneralSettings(new GeneralSettings { DefaultMode = defaultMode });

        return new Context(viewModel, time);
    }

    /// <summary>入力欄へ打ち込む。デバウンスは手で進める。</summary>
    private static async Task TypeAsync(Context context, string text)
    {
        context.ViewModel.OnSearchTextChanged(text);
        context.Time.Advance(MainViewModel.DebounceInterval);
        await context.ViewModel.PendingWorkForTesting;
    }

    // ---- CurrentMode ----

    [Fact]
    public async Task CurrentMode_FollowsTheOpenList()
    {
        var context = Create();

        Assert.Equal(AppMode.RecentFiles, context.ViewModel.CurrentMode);

        await context.ViewModel.OpenLauncherAsync();
        Assert.Equal(AppMode.Apps, context.ViewModel.CurrentMode);

        await context.ViewModel.OpenFavoritesAsync();
        Assert.Equal(AppMode.Favorites, context.ViewModel.CurrentMode);
    }

    // ---- 切り替えコマンド----

    [Fact]
    public async Task RecentCommand_ReturnsToTheRecentListFromFavorites()
    {
        // **お気に入りの入力欄はコマンドを解釈しない**が、モードの 3 つだけは例外。
        var context = Create();
        await context.ViewModel.OpenFavoritesAsync();

        await TypeAsync(context, "/recent");

        Assert.Equal(AppMode.RecentFiles, context.ViewModel.CurrentMode);
        Assert.Equal(string.Empty, context.ViewModel.SearchText);
    }

    [Fact]
    public async Task ModeCommands_WorkFromInsideTheLauncher()
    {
        var context = Create();
        await context.ViewModel.OpenLauncherAsync();

        await TypeAsync(context, "/favorites");
        Assert.Equal(AppMode.Favorites, context.ViewModel.CurrentMode);

        await TypeAsync(context, "/app");
        Assert.Equal(AppMode.Apps, context.ViewModel.CurrentMode);

        await TypeAsync(context, "/recent");
        Assert.Equal(AppMode.RecentFiles, context.ViewModel.CurrentMode);
    }

    [Fact]
    public async Task ModeCommand_ForTheCurrentModeOnlyClearsTheInput()
    {
        // 要件「表示中のモードと同じモードへのコマンドは、入力欄を空にするだけ」。
        var context = Create();
        await context.ViewModel.OpenFavoritesAsync();
        await TypeAsync(context, "予算");
        Assert.Single(context.ViewModel.FavoriteResults);

        await TypeAsync(context, "/favorites");

        Assert.Equal(AppMode.Favorites, context.ViewModel.CurrentMode);
        Assert.Equal(string.Empty, context.ViewModel.SearchText);
        Assert.Single(context.ViewModel.FavoriteResults);
    }

    [Fact]
    public async Task OtherSlashWordsStayFilterWordsInsideAMode()
    {
        // モードとして解釈するのは 3 つだけ。それ以外の `/` は絞り込みの語のまま。
        var context = Create();
        await context.ViewModel.OpenFavoritesAsync();

        await TypeAsync(context, "/file");

        Assert.Equal(AppMode.Favorites, context.ViewModel.CurrentMode);
        Assert.Empty(context.ViewModel.FavoriteResults);
    }

    [Fact]
    public async Task RecentCommand_InTheRecentListOnlyClearsTheInput()
    {
        var context = Create();
        await TypeAsync(context, "1");
        Assert.Single(context.ViewModel.Results);

        await TypeAsync(context, "/recent");

        Assert.Equal(AppMode.RecentFiles, context.ViewModel.CurrentMode);
        Assert.Equal(string.Empty, context.ViewModel.SearchText);
        Assert.Equal(2, context.ViewModel.Results.Count);
    }

    // ---- Esc の段----

    [Fact]
    public async Task Escape_DoesNotLeaveTheMode()
    {
        // **モードを抜ける段は無い。**開いているものが無ければウィンドウを閉じる。
        var context = Create(AppMode.Favorites);
        await context.ViewModel.OpenLauncherAsync();

        Assert.Equal(EscapeAction.CloseWindow, context.ViewModel.HandleEscape());
        Assert.Equal(AppMode.Apps, context.ViewModel.CurrentMode);
    }

    [Fact]
    public async Task Escape_ClosesThePanelBeforeTheWindow()
    {
        // パネルの段（1・3）は残っている。
        var context = Create();
        await context.ViewModel.SearchAsync();
        await context.ViewModel.OpenFolderPanelAsync();

        Assert.Equal(EscapeAction.ClosedFolderPanel, context.ViewModel.HandleEscape());
        await context.ViewModel.PendingWorkForTesting;

        Assert.Equal(EscapeAction.CloseWindow, context.ViewModel.HandleEscape());
    }

    // ---- 再表示の段----

    /// <summary>
    /// 非表示 → 再表示を通す。実際の経路（<c>MainWindow.Hide</c> → <c>ShowAndFocusAsync</c>）と同じ順。
    /// </summary>
    private static async Task ReshowAsync(Context context)
    {
        context.ViewModel.NotifyHidden();
        await context.ViewModel.PreloadAsync();
        await context.ViewModel.PrepareForShowAsync();

        if (!context.ViewModel.IsPreloaded)
        {
            await context.ViewModel.PreloadAsync();
        }
    }

    [Fact]
    public async Task Reshow_InitializesToTheDefaultMode()
    {
        // 段 7（キーワードを保持しない）。既定モードへ戻り、入力欄は空。
        var context = Create(AppMode.Favorites);
        await TypeAsync(context, "/app");
        Assert.Equal(AppMode.Apps, context.ViewModel.CurrentMode);

        await ReshowAsync(context);

        Assert.Equal(AppMode.Favorites, context.ViewModel.CurrentMode);
        Assert.Equal(string.Empty, context.ViewModel.SearchText);
    }

    [Fact]
    public async Task Reshow_InitializesAfterASuccessfulOpen()
    {
        // 段 1。開けた時点でその操作は終わっている。設定より優先する。
        var context = Create();
        context.ViewModel.KeepSearchTextOnReopen = true;
        await TypeAsync(context, "1");

        var result = await context.ViewModel.OpenSelectedAsync(OpenMode.DefaultApplication);
        Assert.True(result!.Succeeded);

        await ReshowAsync(context);

        Assert.Equal(string.Empty, context.ViewModel.SearchText);
    }

    [Fact]
    public async Task Reshow_KeepsTheKeywordWhenTheSettingIsOn()
    {
        // 段 5。キーワードが残っていたときだけ持ち越す。
        var context = Create();
        context.ViewModel.KeepSearchTextOnReopen = true;
        await TypeAsync(context, "1");

        await ReshowAsync(context);

        Assert.Equal("1", context.ViewModel.SearchText);
    }

    [Fact]
    public async Task Reshow_KeepsTheModeWhenTheKeywordIsKept()
    {
        // 段 5 は「閉じたときと同じモード」も戻す。入力欄だけではない。
        var context = Create();
        context.ViewModel.KeepSearchTextOnReopen = true;
        await TypeAsync(context, "/favorites");
        await TypeAsync(context, "予算");

        await ReshowAsync(context);

        Assert.Equal(AppMode.Favorites, context.ViewModel.CurrentMode);
        Assert.Equal("予算", context.ViewModel.SearchText);
    }

    [Fact]
    public async Task Reshow_InitializesWhenTheKeywordWasEmpty()
    {
        // 段 6。設定がオンでも、キーワードが無ければ初期化。
        var context = Create(AppMode.Favorites);
        context.ViewModel.KeepSearchTextOnReopen = true;
        await TypeAsync(context, "/app");
        Assert.Equal(string.Empty, context.ViewModel.SearchText);

        await ReshowAsync(context);

        Assert.Equal(AppMode.Favorites, context.ViewModel.CurrentMode);
    }

    [Fact]
    public async Task Reshow_KeepsTheFolderPanelWhenTheLocationIsRemembered()
    {
        // 段 3。フォルダパネルは階層ごと戻す。**キーワードの設定より優先する。**
        var context = Create();
        context.ViewModel.ApplyFolderPanelSettings(new FolderPanelSettings { KeepLocation = true });
        await context.ViewModel.SearchAsync();
        Assert.True(await context.ViewModel.OpenFolderPanelAsync());

        await ReshowAsync(context);

        Assert.True(context.ViewModel.IsFolderPanelOpen);
    }

    [Fact]
    public async Task Reshow_ClosesTheFolderPanelWhenTheLocationIsNotRemembered()
    {
        // 段 4 → 段 7。設定がオフなら下の段へ落ち、初期化でパネルも畳む。
        var context = Create();
        context.ViewModel.ApplyFolderPanelSettings(new FolderPanelSettings { KeepLocation = false });
        await context.ViewModel.SearchAsync();
        Assert.True(await context.ViewModel.OpenFolderPanelAsync());

        await ReshowAsync(context);

        Assert.False(context.ViewModel.IsFolderPanelOpen);
    }

    // ---- 初期化タイマー----

    [Fact]
    public async Task ResetTimer_InitializesAfterTheConfiguredTime()
    {
        // 段 2。持ち越すはずの回でも、時間が過ぎていれば初期化する。
        var context = Create();
        context.ViewModel.KeepSearchTextOnReopen = true;
        context.ViewModel.ResetTimerEnabled = true;
        context.ViewModel.ResetTimerMinutes = 2;
        await TypeAsync(context, "1");

        context.ViewModel.NotifyHidden();
        context.Time.Advance(TimeSpan.FromMinutes(2));
        await context.ViewModel.PrepareForShowAsync();

        Assert.Equal(string.Empty, context.ViewModel.SearchText);
    }

    [Fact]
    public async Task ResetTimer_KeepsTheStateBeforeTheConfiguredTime()
    {
        var context = Create();
        context.ViewModel.KeepSearchTextOnReopen = true;
        context.ViewModel.ResetTimerEnabled = true;
        context.ViewModel.ResetTimerMinutes = 2;
        await TypeAsync(context, "1");

        context.ViewModel.NotifyHidden();
        context.Time.Advance(TimeSpan.FromMinutes(2) - TimeSpan.FromSeconds(1));
        await context.ViewModel.PrepareForShowAsync();

        Assert.Equal("1", context.ViewModel.SearchText);
    }

    [Fact]
    public async Task ResetTimer_DoesNothingWhileDisabled()
    {
        var context = Create();
        context.ViewModel.KeepSearchTextOnReopen = true;
        context.ViewModel.ResetTimerEnabled = false;
        await TypeAsync(context, "1");

        context.ViewModel.NotifyHidden();
        context.Time.Advance(TimeSpan.FromHours(1));
        await context.ViewModel.PrepareForShowAsync();

        Assert.Equal("1", context.ViewModel.SearchText);
    }

    /// <summary>
    /// **先読みの時点と表示の時点で答えが変わる**（段 2 は時間で決まる）。
    /// 先読みが「持ち越す」で用意していても、表示までに時間が過ぎたら初期化し直す。
    /// </summary>
    [Fact]
    public async Task ResetTimer_ReplansWhenTheTimeElapsesAfterThePreload()
    {
        var context = Create(AppMode.Favorites);
        context.ViewModel.KeepSearchTextOnReopen = true;
        context.ViewModel.ResetTimerEnabled = true;
        context.ViewModel.ResetTimerMinutes = 1;

        await TypeAsync(context, "/app");
        await TypeAsync(context, "電");

        context.ViewModel.NotifyHidden();
        await context.ViewModel.PreloadAsync();
        Assert.Equal(AppMode.Apps, context.ViewModel.CurrentMode);

        context.Time.Advance(TimeSpan.FromMinutes(1));
        await context.ViewModel.PrepareForShowAsync();

        Assert.False(context.ViewModel.IsPreloaded);
        await context.ViewModel.PreloadAsync();

        Assert.Equal(AppMode.Favorites, context.ViewModel.CurrentMode);
        Assert.Equal(string.Empty, context.ViewModel.SearchText);
    }

    // ---- 設定の反映----

    [Fact]
    public async Task ChangingTheDefaultModeDoesNotSwitchTheCurrentList()
    {
        // 設定画面はメイン画面の上で開く。裏の一覧が入れ替わるのは見えない。
        var context = Create();
        Assert.Equal(AppMode.RecentFiles, context.ViewModel.CurrentMode);

        context.ViewModel.ApplyGeneralSettings(new GeneralSettings { DefaultMode = AppMode.Favorites });

        Assert.Equal(AppMode.Favorites, context.ViewModel.DefaultMode);
        Assert.Equal(AppMode.RecentFiles, context.ViewModel.CurrentMode);

        // 切り替わるのは次の再表示から。
        await ReshowAsync(context);
        Assert.Equal(AppMode.Favorites, context.ViewModel.CurrentMode);
    }
    // ---- アイコンを押してモードを送る----

    [Fact]
    public async Task CyclingGoesThroughTheThreeModesAndComesBack()
    {
        // 順番はアイコンが示している順。一巡すると元へ戻る。
        var context = Create();
        Assert.Equal(AppMode.RecentFiles, context.ViewModel.CurrentMode);

        Assert.True(await context.ViewModel.CycleModeAsync());
        Assert.Equal(AppMode.Apps, context.ViewModel.CurrentMode);

        Assert.True(await context.ViewModel.CycleModeAsync());
        Assert.Equal(AppMode.Favorites, context.ViewModel.CurrentMode);

        Assert.True(await context.ViewModel.CycleModeAsync());
        Assert.Equal(AppMode.RecentFiles, context.ViewModel.CurrentMode);
    }

    [Fact]
    public async Task CyclingStartsFromWhateverIsShowingNotFromTheDefault()
    {
        // 既定が何であっても、送る先はいま出ているモードの次。
        var context = Create(AppMode.Favorites);
        await context.ViewModel.PreloadAsync();
        Assert.Equal(AppMode.Favorites, context.ViewModel.CurrentMode);

        await context.ViewModel.CycleModeAsync();

        Assert.Equal(AppMode.RecentFiles, context.ViewModel.CurrentMode);
    }

    [Fact]
    public async Task CyclingDoesNothingWhileTheFolderPanelIsOpen()
    {
        // **フォルダパネルは 3 つと同列ではない**。閉じたときに戻る先を覚えているので、
        // 下のモードを差し替えると帰る先が変わる。
        var context = Create();
        await context.ViewModel.SearchAsync();
        Assert.True(await context.ViewModel.OpenFolderPanelAsync());

        Assert.False(await context.ViewModel.CycleModeAsync());
        Assert.Equal(AppMode.RecentFiles, context.ViewModel.CurrentMode);
        Assert.True(context.ViewModel.IsFolderPanelOpen);
    }

    [Fact]
    public async Task CyclingClearsTheSearchTextLikeTheModeCommandsDo()
    {
        // 送った先で絞り込みの当て先が変わる。前の検索語を持ち込むと結果が説明できない。
        // `/app` と `/favorites` の扱いに揃える。
        var context = Create();
        await TypeAsync(context, "予算");

        await context.ViewModel.CycleModeAsync();

        Assert.Equal(AppMode.Apps, context.ViewModel.CurrentMode);
        Assert.Equal(string.Empty, context.ViewModel.SearchText);
    }
}
