using System.Diagnostics;
using Spellbook.App.ViewModels;
using Spellbook.Core.Domain;
using Spellbook.Core.Folders;
using Spellbook.Core.Settings;
using Spellbook.Platform.Windows.Folders;
using Spellbook.Platform.Windows.Shell;
using Spellbook.Tests.Shared;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>お気に入りモードの状態遷移。</summary>
public sealed class FavoritesViewModelTests
{
    private sealed class StubProbe(ExistenceResult result = ExistenceResult.Exists) : ITargetExistenceProbe
    {
        public List<string> Checked { get; } = [];

        public ExistenceResult Check(string targetPath, TargetKind kind)
        {
            Checked.Add(targetPath);
            return result;
        }
    }

    private sealed class RecordingStarter : IProcessStarter
    {
        public List<ProcessStartInfo> Started { get; } = [];

        public void Start(ProcessStartInfo startInfo) => Started.Add(startInfo);
    }

    private sealed record Context(
        MainViewModel ViewModel,
        FakeRepository Repository,
        FakeFavoriteRepository Favorites,
        RecordingStarter Starter,
        StubProbe Probe,
        ManualTimeProvider Time);

    private static FavoriteEntry Fav(
        string displayName,
        string targetPath = @"C:\work\a.txt",
        TargetKind kind = TargetKind.File,
        params string[] tags) =>
        FavoriteEntry.Create(displayName, targetPath, kind, tags);

    private static Context Create(ExistenceResult existence = ExistenceResult.Exists)
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\work\doc\memo.txt", @"C:\work\doc\plan.txt");

        var favorites = new FakeFavoriteRepository();
        var starter = new RecordingStarter();
        var probe = new StubProbe(existence);
        var time = new ManualTimeProvider();

        var viewModel = new MainViewModel(
            repository,
            new ShellLauncher(probe, starter),
            time,
            logger: null,
            inspector: new FakeTargetInspector(),
            favorites: favorites);

        return new Context(viewModel, repository, favorites, starter, probe, time);
    }

    /// <summary>入力欄へ打ち込む。デバウンスは手で進める。</summary>
    private static async Task FilterAsync(Context context, string text)
    {
        context.ViewModel.OnSearchTextChanged(text);
        context.Time.Advance(MainViewModel.DebounceInterval);
        await context.ViewModel.PendingWorkForTesting;
    }

    private static async Task<Context> OpenAsync(params FavoriteEntry[] entries)
    {
        var context = Create();
        context.Favorites.Seed(entries);
        await context.ViewModel.SearchAsync();

        Assert.True(await context.ViewModel.OpenFavoritesAsync());
        return context;
    }

    private static string[] Names(Context context) =>
        [.. context.ViewModel.FavoriteResults.Select(e => e.DisplayName)];

    // ---- 切り替え ----

    [Fact]
    public async Task Open_ShowsTheFavoritesInTheStoredOrder()
    {
        var context = await OpenAsync(Fav("A"), Fav("B"), Fav("C"));

        Assert.True(context.ViewModel.IsFavoritesOpen);
        Assert.Equal(["A", "B", "C"], Names(context));
    }

    [Fact]
    public async Task Open_ClearsTheSearchText()
    {
        // 当て先が変わるので、前の検索語を持ち込むと結果が説明できない。
        var context = Create();
        context.Favorites.Seed(Fav("A"));
        await FilterAsync(context, "memo");

        await context.ViewModel.OpenFavoritesAsync();

        Assert.Equal(string.Empty, context.ViewModel.SearchText);
    }

    [Fact]
    public async Task Open_ViaSlashCommand()
    {
        var context = Create();
        context.Favorites.Seed(Fav("A"));

        await FilterAsync(context, "/favorites");

        Assert.True(context.ViewModel.IsFavoritesOpen);
    }

    [Fact]
    public async Task Open_WithoutARepositoryDoesNothing()
    {
        var repository = new FakeRepository();
        var viewModel = new MainViewModel(repository, new ShellLauncher(new StubProbe(), new RecordingStarter()));

        Assert.False(await viewModel.OpenFavoritesAsync());
        Assert.False(viewModel.IsFavoritesOpen);
    }

    [Fact]
    public async Task Open_ClosesTheLauncher()
    {
        // 一覧の差し替え同士は重ならない。後から入ったほうが前のを畳む。
        var context = Create();
        context.Favorites.Seed(Fav("A"));
        await context.ViewModel.SearchAsync();

        await context.ViewModel.OpenFavoritesAsync();

        Assert.True(context.ViewModel.IsFavoritesOpen);
        Assert.False(context.ViewModel.IsLauncherOpen);
    }

    /// <summary>**`Esc` ではモードを抜けない**。抜けるのは次の再表示。</summary>
    [Fact]
    public async Task Escape_ClosesTheWindowInsteadOfLeavingTheMode()
    {
        var context = await OpenAsync(Fav("A"));

        Assert.Equal(EscapeAction.CloseWindow, context.ViewModel.HandleEscape());

        Assert.True(context.ViewModel.IsFavoritesOpen);
    }

    [Fact]
    public async Task Escape_ClearsTheFilterBeforeClosingTheWindow()
    {
        // **他のモードと同じ段**。
        // 入力を消す → ウィンドウを閉じる、の順に 1 段ずつ。
        var context = await OpenAsync(Fav("A"));
        context.ViewModel.ApplyGeneralSettings(new GeneralSettings { ClearSearchTextWithEscape = true });
        await FilterAsync(context, "A");

        Assert.Equal(EscapeAction.ClearedSearchText, context.ViewModel.HandleEscape());

        // キーワードの消去も入力として扱われるので、デバウンスを進めないと終わらない。
        context.Time.Advance(MainViewModel.DebounceInterval);
        await context.ViewModel.PendingWorkForTesting;
        Assert.True(context.ViewModel.IsFavoritesOpen);

        // 2 段目でウィンドウを閉じる。モードは開いたまま（次の再表示で既定へ戻る）。
        Assert.Equal(EscapeAction.CloseWindow, context.ViewModel.HandleEscape());
        Assert.True(context.ViewModel.IsFavoritesOpen);
    }

    [Fact]
    public async Task Escape_DoesNotCloseTheWindowWhileAPanelIsOpen()
    {
        // **画面側がこの値を取りこぼすとウィンドウごと消える**（実機で踏んだ）。
        // モードを抜ける段は無くなったが、**パネルの段は残っている。**
        var context = Create();
        context.Favorites.Seed(Fav("作業フォルダ", @"C:\work", TargetKind.Folder));

        var viewModel = new MainViewModel(
            context.Repository,
            new ShellLauncher(context.Probe, context.Starter),
            context.Time,
            logger: null,
            inspector: new FakeTargetInspector(),
            folderEnumerator: new StubFolderEnumerator(),
            favorites: context.Favorites);

        await viewModel.SearchAsync();
        await viewModel.OpenFavoritesAsync();
        Assert.True(await viewModel.OpenFolderPanelAsync());

        var action = viewModel.HandleEscape();
        await viewModel.PendingWorkForTesting;

        Assert.NotEqual(EscapeAction.CloseWindow, action);
        Assert.False(viewModel.IsFolderPanelOpen);

        // パネルを閉じてもモードは残る。次の `Esc` でウィンドウを閉じる。
        Assert.True(viewModel.IsFavoritesOpen);
        Assert.Equal(EscapeAction.CloseWindow, viewModel.HandleEscape());
    }

    // ---- 空と 0 件----

    [Fact]
    public async Task Empty_IsDistinctFromNoMatches()
    {
        // **次にする操作が違う**（登録する／絞り込みを消す）。
        var empty = await OpenAsync();

        Assert.True(empty.ViewModel.HasNoFavorites);
        Assert.False(empty.ViewModel.IsFavoriteListEmpty);

        var filtered = await OpenAsync(Fav("A"));
        await FilterAsync(filtered, "該当なし");

        Assert.False(filtered.ViewModel.HasNoFavorites);
        Assert.True(filtered.ViewModel.IsFavoriteListEmpty);
    }

    // ---- 絞り込み----

    [Fact]
    public async Task Filter_MatchesTheDisplayNameAndPath()
    {
        var context = await OpenAsync(
            Fav("今期の予算", @"C:\work\keiri.xlsx"),
            Fav("会議のメモ", @"C:\work\memo.txt"));

        await FilterAsync(context, "予算");
        Assert.Equal(["今期の予算"], Names(context));

        await FilterAsync(context, "memo");
        Assert.Equal(["会議のメモ"], Names(context));
    }

    [Fact]
    public async Task Filter_TagsNeedAHashByDefault()
    {
        var context = await OpenAsync(Fav("資料", @"C:\work\a.txt", TargetKind.File, "経理"));

        await FilterAsync(context, "経理");
        Assert.Empty(context.ViewModel.FavoriteResults);

        await FilterAsync(context, "#経理");
        Assert.Equal(["資料"], Names(context));
    }

    [Fact]
    public async Task Filter_TagIsExact()
    {
        // **`#経理` は「経理部」に当たらない**。
        var context = await OpenAsync(Fav("資料", @"C:\work\a.txt", TargetKind.File, "経理部"));

        await FilterAsync(context, "#経理");

        Assert.Empty(context.ViewModel.FavoriteResults);
    }

    [Fact]
    public async Task Filter_MatchesTagsWithoutHashWhenTheSettingIsOn()
    {
        var context = await OpenAsync(Fav("資料", @"C:\work\a.txt", TargetKind.File, "経理"));

        context.ViewModel.ApplyFavoriteSettings(new FavoriteSettings { MatchTagsWithoutHash = true });

        // **設定を切り替えたら、その場で絞り直す。**読み直しは要らない。
        Assert.Equal(["資料"], Names(context));

        await FilterAsync(context, "経理");
        Assert.Equal(["資料"], Names(context));
    }

    [Fact]
    public async Task Filter_DoesNotQueryTheRepositoryAgain()
    {
        // **絞り込みは読み込んだ全件の上で行う**。問い合わせ直さない。
        var context = await OpenAsync(Fav("A"), Fav("B"));
        var reads = context.Favorites.Reads;

        await FilterAsync(context, "A");
        await FilterAsync(context, "B");

        Assert.Equal(reads, context.Favorites.Reads);
    }

    // ---- 開く ----

    [Fact]
    public async Task Enter_OpensTheTargetAndHidesTheWindow()
    {
        var context = await OpenAsync(Fav("今期の予算", @"C:\work\keiri.xlsx"));
        var hidden = false;
        context.ViewModel.HideRequested += () => hidden = true;

        var result = await context.ViewModel.OpenSelectedFavoriteAsync(OpenMode.DefaultApplication);

        Assert.True(result?.Succeeded);
        Assert.True(hidden);
        Assert.Equal(@"C:\work\keiri.xlsx", Assert.Single(context.Starter.Started).FileName);
    }

    [Fact]
    public async Task AltNumber_OpensTheNthRow()
    {
        var context = await OpenAsync(Fav("A", @"C:\a.txt"), Fav("B", @"C:\b.txt"));

        await context.ViewModel.OpenFavoriteAtAsync(2);

        Assert.Equal(@"C:\b.txt", Assert.Single(context.Starter.Started).FileName);
        Assert.Equal(1, context.ViewModel.SelectedIndex);
    }

    [Fact]
    public async Task AltNumber_BeyondTheLastRowDoesNothing()
    {
        var context = await OpenAsync(Fav("A"));

        Assert.Null(await context.ViewModel.OpenFavoriteAtAsync(5));
        Assert.Empty(context.Starter.Started);
    }

    // ---- 見つからない記録----

    [Fact]
    public async Task Open_RecordsMissingWhenTheTargetIsGone()
    {
        var context = Create(ExistenceResult.Missing);
        context.Favorites.Seed(Fav("消えた", @"C:\gone.txt"));
        await context.ViewModel.SearchAsync();
        await context.ViewModel.OpenFavoritesAsync();

        var result = await context.ViewModel.OpenSelectedFavoriteAsync(OpenMode.DefaultApplication);

        Assert.False(result?.Succeeded);
        Assert.Equal(1, context.Favorites.MissingUpdates);

        // 表示中の行にもその場で反映される。
        Assert.True(context.ViewModel.FavoriteResults[0].IsMissing);
    }

    [Fact]
    public async Task Open_ClearsTheRecordWhenTheTargetIsBack()
    {
        var context = Create();
        context.Favorites.Seed(Fav("戻った", @"C:\back.txt") with { IsMissing = true });
        await context.ViewModel.SearchAsync();
        await context.ViewModel.OpenFavoritesAsync();

        Assert.True(context.ViewModel.FavoriteResults[0].IsMissing);

        await context.ViewModel.OpenSelectedFavoriteAsync(OpenMode.DefaultApplication);

        Assert.False(context.ViewModel.FavoriteResults[0].IsMissing);
    }

    [Fact]
    public async Task Open_DoesNotWriteWhenTheRecordIsUnchanged()
    {
        // 開くたびに UPDATE を投げる意味が無い。
        var context = await OpenAsync(Fav("A"));

        await context.ViewModel.OpenSelectedFavoriteAsync(OpenMode.DefaultApplication);

        Assert.Equal(0, context.Favorites.MissingUpdates);
    }

    [Fact]
    public async Task ListingDoesNotCheckExistence()
    {
        // **要件の禁止事項。**一覧を出すたびに全件を確かめてはいけない。
        var context = await OpenAsync(Fav("A"), Fav("B"), Fav("C"));

        await FilterAsync(context, "A");

        Assert.Empty(context.Probe.Checked);
    }

    [Fact]
    public async Task CtrlEnter_DoesNotTouchTheMissingRecord()
    {
        // `Ctrl+Enter` は親フォルダの存在を見ており、対象そのものの結果ではない。
        var context = Create(ExistenceResult.Missing);
        context.Favorites.Seed(Fav("A", @"C:\work\a.txt"));
        await context.ViewModel.SearchAsync();
        await context.ViewModel.OpenFavoritesAsync();

        await context.ViewModel.OpenSelectedFavoriteAsync(OpenMode.ParentFolder);

        Assert.Equal(0, context.Favorites.MissingUpdates);
    }

    // ---- フォルダパネルとの重なり----

    [Fact]
    public async Task FolderPanel_OpensOverFavorites()
    {
        // **2 つの状態が同時に立つ。**画面側はどちらのモード表示を出すかを
        // 決める必要がある（出しっぱなしにすると重なって出た）。
        var context = Create();
        context.Favorites.Seed(Fav("作業フォルダ", @"C:\work", TargetKind.Folder));

        var enumerator = new StubFolderEnumerator();
        var viewModel = new MainViewModel(
            context.Repository,
            new ShellLauncher(context.Probe, context.Starter),
            context.Time,
            logger: null,
            inspector: new FakeTargetInspector(),
            folderEnumerator: enumerator,
            favorites: context.Favorites);

        await viewModel.SearchAsync();
        await viewModel.OpenFavoritesAsync();
        Assert.True(await viewModel.OpenFolderPanelAsync());

        Assert.True(viewModel.IsFolderPanelOpen);
        Assert.True(viewModel.IsFavoritesOpen);
    }

    [Fact]
    public async Task FolderPanel_ClosingReturnsToFavorites()
    {
        // 寄り道から帰った先が別の一覧にならないこと。
        var context = Create();
        context.Favorites.Seed(Fav("作業フォルダ", @"C:\work", TargetKind.Folder));

        var viewModel = new MainViewModel(
            context.Repository,
            new ShellLauncher(context.Probe, context.Starter),
            context.Time,
            logger: null,
            inspector: new FakeTargetInspector(),
            folderEnumerator: new StubFolderEnumerator(),
            favorites: context.Favorites);

        await viewModel.SearchAsync();
        await viewModel.OpenFavoritesAsync();
        await viewModel.OpenFolderPanelAsync();

        viewModel.CloseFolderPanel();
        await viewModel.PendingWorkForTesting;

        Assert.False(viewModel.IsFolderPanelOpen);
        Assert.True(viewModel.IsFavoritesOpen);
        Assert.Equal(["作業フォルダ"], viewModel.FavoriteResults.Select(e => e.DisplayName));
    }

    [Fact]
    public async Task FolderPanel_ClosingKeepsTheFavoriteFilter()
    {
        // `CloseFolderPanel` がキーワードを戻した直後に、
        // `OpenFavoritesAsync` の既定（入力欄を空にする）がそれを消していた。
        var context = Create();
        context.Favorites.Seed(
            Fav("作業フォルダ", @"C:\work", TargetKind.Folder),
            Fav("見積", @"C:\estimate.xlsx"));

        var viewModel = new MainViewModel(
            context.Repository,
            new ShellLauncher(context.Probe, context.Starter),
            context.Time,
            logger: null,
            inspector: new FakeTargetInspector(),
            folderEnumerator: new StubFolderEnumerator(),
            favorites: context.Favorites);

        await viewModel.SearchAsync();
        await viewModel.OpenFavoritesAsync();
        // デバウンスは手で進める。進めないと待ちが返らない。
        viewModel.OnSearchTextChanged("作業");
        context.Time.Advance(MainViewModel.DebounceInterval);
        await viewModel.PendingWorkForTesting;
        Assert.Equal(["作業フォルダ"], viewModel.FavoriteResults.Select(e => e.DisplayName));

        await viewModel.OpenFolderPanelAsync();
        viewModel.CloseFolderPanel();
        await viewModel.PendingWorkForTesting;

        Assert.Equal("作業", viewModel.SearchText);
        Assert.Equal(["作業フォルダ"], viewModel.FavoriteResults.Select(e => e.DisplayName));
    }

    [Fact]
    public async Task FolderPanel_ClosingRestoresTheSelectedFavorite()
    {
        // 結果一覧と揃える。**選ぶのは絞り込みの後**（先に選んでも上書きされる）。
        var context = Create();
        context.Favorites.Seed(
            Fav("作業フォルダ", @"C:\work", TargetKind.Folder),
            Fav("資料フォルダ", @"C:\docs", TargetKind.Folder));

        var viewModel = new MainViewModel(
            context.Repository,
            new ShellLauncher(context.Probe, context.Starter),
            context.Time,
            logger: null,
            inspector: new FakeTargetInspector(),
            folderEnumerator: new StubFolderEnumerator(),
            favorites: context.Favorites);

        await viewModel.SearchAsync();
        await viewModel.OpenFavoritesAsync();
        viewModel.MoveSelection(1);
        var selected = viewModel.SelectedFavorite?.DisplayName;

        await viewModel.OpenFolderPanelAsync();
        viewModel.CloseFolderPanel();
        await viewModel.PendingWorkForTesting;

        Assert.Equal(selected, viewModel.SelectedFavorite?.DisplayName);
    }

    /// <summary>中身の無い階層を返すだけの列挙器。ファイルシステムへは触れない。</summary>
    private sealed class StubFolderEnumerator : IFolderEnumerator
    {
        public Task<FolderEnumerationResult> EnumerateAsync(
            string path,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(FolderEnumerationResult.Success([]));
    }

    // ---- 選択の移動 ----

    [Fact]
    public async Task MoveSelection_WalksTheFavorites()
    {
        var context = await OpenAsync(Fav("A"), Fav("B"), Fav("C"));

        Assert.Equal(0, context.ViewModel.SelectedIndex);

        context.ViewModel.MoveSelection(1);
        Assert.Equal(1, context.ViewModel.SelectedIndex);

        context.ViewModel.MoveSelection(10);
        Assert.Equal(2, context.ViewModel.SelectedIndex);
    }
}
