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

/// <summary>
/// フォルダパネルの状態遷移。
/// </summary>
public sealed class FolderPanelViewModelTests
{
    private static readonly DateTimeOffset Modified =
        new(2026, 8, 20, 10, 0, 0, TimeSpan.FromHours(9));

    private sealed class StubProbe : ITargetExistenceProbe
    {
        public ExistenceResult Check(string targetPath, TargetKind kind) => ExistenceResult.Exists;
    }

    private sealed class RecordingStarter : IProcessStarter
    {
        public List<ProcessStartInfo> Started { get; } = [];

        public void Start(ProcessStartInfo startInfo) => Started.Add(startInfo);
    }

    /// <summary>階層ごとの中身を辞書で持つ列挙器。ファイルシステムへは触れない。</summary>
    private sealed class FakeEnumerator : IFolderEnumerator
    {
        private readonly Dictionary<string, IReadOnlyList<FolderEntry>> _levels =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>列挙した回数。**同じ階層を読み直していないか**の検証に使う。</summary>
        public int Calls { get; private set; }

        public List<string> Requested { get; } = [];

        /// <summary>この階層は失敗させる。</summary>
        public HashSet<string> Failing { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>完了させずに待たせる。中止の検証に使う。</summary>
        public TaskCompletionSource? Gate { get; set; }

        public void Add(string path, params FolderEntry[] entries) => _levels[path] = entries;

        public async Task<FolderEnumerationResult> EnumerateAsync(
            string path,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Requested.Add(path);

            if (Gate is { } gate)
            {
                // 中止されるまで返さない。実時間で待たない。
                await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (Failing.Contains(path))
            {
                return FolderEnumerationResult.Failure(FolderFailureReason.AccessDenied);
            }

            var entries = _levels.TryGetValue(path, out var found) ? found : [];
            progress?.Report(entries.Count);

            return FolderEnumerationResult.Success(entries);
        }
    }

    /// <summary>写した内容を覚えるだけのクリップボード。</summary>
    private sealed class FakeClipboard : ITextClipboard
    {
        /// <summary>写せなかったことにする。</summary>
        public bool Fails { get; set; }

        public string? Text { get; private set; }

        public bool TrySetText(string text)
        {
            if (Fails)
            {
                return false;
            }

            Text = text;
            return true;
        }
    }

    private sealed record Context(
        MainViewModel ViewModel,
        FakeRepository Repository,
        FakeEnumerator Enumerator,
        RecordingStarter Starter,
        ManualTimeProvider Time,
        FakeClipboard Clipboard);

    /// <summary>入力欄へ打ち込む。デバウンスは手で進める。</summary>
    private static async Task FilterAsync(Context context, string text)
    {
        context.ViewModel.OnSearchTextChanged(text);
        context.Time.Advance(MainViewModel.DebounceInterval);
        await context.ViewModel.PendingWorkForTesting;
    }

    private static FolderEntry File(string parent, string name, bool hidden = false) =>
        FolderEntry.Create(FolderPath.Combine(parent, name), TargetKind.File, Modified, hidden);

    private static FolderEntry Folder(string parent, string name) =>
        FolderEntry.Create(FolderPath.Combine(parent, name), TargetKind.Folder, Modified);

    private static Context Create()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\work\doc\memo.txt", @"C:\work\doc\plan.txt");

        var enumerator = new FakeEnumerator();
        enumerator.Add(@"C:\work\doc", File(@"C:\work\doc", "memo.txt"), Folder(@"C:\work\doc", "sub"));
        enumerator.Add(
            @"C:\work\doc\sub",
            Folder(@"C:\work\doc\sub", "slow"),
            File(@"C:\work\doc\sub", "deep.txt"));
        enumerator.Add(@"C:\work\doc\sub\slow");
        enumerator.Add(@"C:\work", Folder(@"C:\work", "doc"));

        var starter = new RecordingStarter();
        var time = new ManualTimeProvider();
        var clipboard = new FakeClipboard();

        var viewModel = new MainViewModel(
            repository,
            new ShellLauncher(new StubProbe(), starter),
            time,
            logger: null,
            inspector: new FakeTargetInspector(),
            folderEnumerator: enumerator,
            clipboard: clipboard);

        return new Context(viewModel, repository, enumerator, starter, time, clipboard);
    }

    private static async Task<Context> OpenAsync()
    {
        var context = Create();
        await context.ViewModel.SearchAsync();
        context.ViewModel.SelectedIndex = 0;

        Assert.True(await context.ViewModel.OpenFolderPanelAsync());
        return context;
    }

    // ---- 開く ----

    [Fact]
    public async Task Open_UsesTheParentFolderOfTheSelectedFile()
    {
        var context = await OpenAsync();

        Assert.True(context.ViewModel.IsFolderPanelOpen);
        Assert.Equal(@"C:\work\doc", context.ViewModel.FolderPath);
        Assert.Equal(FolderPanelStatus.Ready, context.ViewModel.FolderStatus);
    }

    [Fact]
    public async Task Open_UsesTheFolderItselfWhenTheSelectionIsAFolder()
    {
        var context = Create();
        context.Repository.SeedFolders(@"C:\work\doc");
        await context.ViewModel.SearchAsync();
        context.ViewModel.SelectedIndex = 0;

        Assert.True(await context.ViewModel.OpenFolderPanelAsync());

        Assert.Equal(@"C:\work\doc", context.ViewModel.FolderPath);
    }

    [Fact]
    public async Task Open_SelectsTheItemThatWasSelectedInTheResults()
    {
        var context = await OpenAsync();

        // Recent の一覧で選んでいたファイルが、親の中で選ばれている。
        Assert.Equal(@"C:\work\doc\memo.txt", context.ViewModel.SelectedFolderRow?.Path);
    }

    [Fact]
    public async Task Open_LeavesTheSelectionAtTheTopForAFolder()
    {
        var context = Create();
        context.Repository.SeedFolders(@"C:\work\doc");
        await context.ViewModel.SearchAsync();
        context.ViewModel.SelectedIndex = 0;

        await context.ViewModel.OpenFolderPanelAsync();

        // フォルダを選んでいたときは、その中身が出る。自分自身は一覧に無い。
        // 「..」は置かないので、先頭は最初の実項目。
        Assert.Equal(0, context.ViewModel.SelectedIndex);
        Assert.Equal(@"C:\work\doc\sub", context.ViewModel.SelectedFolderRow?.Path);
    }

    [Fact]
    public async Task Open_DoesNotSelectWhenReopeningTheRememberedLocation()
    {
        var context = await OpenAsync();

        // doc → sub と入ってから、Esc 以外で閉じる（場所を覚えたまま）。
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();
        context.ViewModel.CloseFolderPanel(forget: false);
        await context.ViewModel.PendingWorkForTesting;

        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.OpenFolderPanelAsync();

        // 覚えている場所（sub）が開く。そこに Recent の対象は居ないので先頭のまま。
        Assert.Equal(@"C:\work\doc\sub", context.ViewModel.FolderPath);
        Assert.Equal(0, context.ViewModel.SelectedIndex);
    }

    [Fact]
    public async Task Open_DoesNothingWithoutASelection()
    {
        var context = Create();
        context.Repository.Seed();
        await context.ViewModel.SearchAsync();

        Assert.False(await context.ViewModel.OpenFolderPanelAsync());
        Assert.False(context.ViewModel.IsFolderPanelOpen);
    }

    [Fact]
    public async Task Open_ListsOnlyTheContents()
    {
        var context = await OpenAsync();

        // **「..（親フォルダへ）」の行は置かない**。移動はツールバーが受け持つ。
        // 並びはフォルダが先、ファイルが後。
        Assert.Equal(2, context.ViewModel.FolderRows.Count);
        Assert.Equal(@"C:\work\doc\sub", context.ViewModel.FolderRows[0].Path);
        Assert.Equal(@"C:\work\doc\memo.txt", context.ViewModel.FolderRows[1].Path);
    }

    [Fact]
    public async Task CanGoUp_IsFalseAtTheRoot()
    {
        var context = Create();
        context.Enumerator.Add(@"C:\", Folder(@"C:\", "work"));
        context.Repository.SeedFolders(@"C:\");
        await context.ViewModel.SearchAsync();
        context.ViewModel.SelectedIndex = 0;

        await context.ViewModel.OpenFolderPanelAsync();

        // ツールバーの「親へ」は淡くなる。行が消えるのではない。
        Assert.False(context.ViewModel.CanGoFolderUp);
        Assert.Single(context.ViewModel.FolderRows);
    }

    // ---- 移動 ----

    [Fact]
    public async Task Enter_OnAFolder_EntersItWithoutClosingTheWindow()
    {
        var context = await OpenAsync();
        var hidden = false;
        context.ViewModel.HideRequested += () => hidden = true;

        // 0 = sub（フォルダが先）、1 = memo.txt
        context.ViewModel.SelectedIndex = 0;
        Assert.Null(await context.ViewModel.ActivateFolderRowAsync());

        Assert.Equal(@"C:\work\doc\sub", context.ViewModel.FolderPath);
        Assert.False(hidden);
    }

    [Fact]
    public async Task Enter_OnAFile_OpensItAndHidesTheWindow()
    {
        var context = await OpenAsync();
        var hidden = false;
        context.ViewModel.HideRequested += () => hidden = true;

        context.ViewModel.SelectedIndex = 1;
        var result = await context.ViewModel.ActivateFolderRowAsync();

        Assert.True(result?.Succeeded);
        Assert.True(hidden);
    }

    [Fact]
    public async Task GoUp_MovesToTheParent_AndStopsAtTheRoot()
    {
        var context = await OpenAsync();

        Assert.True(await context.ViewModel.GoFolderUpAsync());
        Assert.Equal(@"C:\work", context.ViewModel.FolderPath);

        context.Enumerator.Add(@"C:\");
        Assert.True(await context.ViewModel.GoFolderUpAsync());
        Assert.Equal(@"C:\", context.ViewModel.FolderPath);

        Assert.False(await context.ViewModel.GoFolderUpAsync());
    }

    [Fact]
    public async Task GoUp_SelectsTheFolderWeCameFrom()
    {
        var context = await OpenAsync();

        // doc → sub と入ってから戻る。
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();
        Assert.Equal(@"C:\work\doc\sub", context.ViewModel.FolderPath);

        Assert.True(await context.ViewModel.GoFolderUpAsync());

        // エクスプローラーと同じ。上がった先で元いたフォルダが選ばれている。
        Assert.Equal(@"C:\work\doc", context.ViewModel.FolderPath);
        Assert.Equal(@"C:\work\doc\sub", context.ViewModel.SelectedFolderRow?.Path);
    }

    [Fact]
    public async Task GoUp_FallsBackToTheFirstRowWhenTheChildIsNotListed()
    {
        var context = await OpenAsync();

        // 親の一覧に子が出てこない場合（隠し指定など）。先頭のままにする。
        context.Enumerator.Add(@"C:\work", File(@"C:\work", "他.txt"));

        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();
        await context.ViewModel.GoFolderUpAsync();
        await context.ViewModel.GoFolderUpAsync();

        Assert.Equal(@"C:\work", context.ViewModel.FolderPath);
        Assert.Equal(0, context.ViewModel.SelectedIndex);
    }

    [Fact]
    public async Task AltNumber_CountsTheFirstRealItemAsTheFirstRow()
    {
        var context = await OpenAsync();

        // **「..」を廃止したので 1 番目は最初の実項目**。以前は親へ上がっていた。
        Assert.Null(await context.ViewModel.ActivateFolderRowAtAsync(1));

        Assert.Equal(@"C:\work\doc\sub", context.ViewModel.FolderPath);
    }

    [Fact]
    public async Task AltNumber_DoesNothingBeyondTheLastRow()
    {
        var context = await OpenAsync();

        Assert.Null(await context.ViewModel.ActivateFolderRowAtAsync(5));
        Assert.Equal(@"C:\work\doc", context.ViewModel.FolderPath);
    }

    // ---- 履歴----

    [Fact]
    public async Task History_WalksBackAndForward()
    {
        var context = await OpenAsync();
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();

        Assert.True(await context.ViewModel.GoFolderBackAsync());
        Assert.Equal(@"C:\work\doc", context.ViewModel.FolderPath);

        Assert.True(await context.ViewModel.GoFolderForwardAsync());
        Assert.Equal(@"C:\work\doc\sub", context.ViewModel.FolderPath);
    }

    [Fact]
    public async Task GoBack_SelectsTheFolderWeCameFrom()
    {
        var context = await OpenAsync();

        // doc → sub と入ってから戻る。
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();

        Assert.True(await context.ViewModel.GoFolderBackAsync());

        // エクスプローラーと同じ。戻った先で元いたフォルダが選ばれている。
        Assert.Equal(@"C:\work\doc", context.ViewModel.FolderPath);
        Assert.Equal(@"C:\work\doc\sub", context.ViewModel.SelectedFolderRow?.Path);
    }

    [Fact]
    public async Task GoForward_SelectsTheFolderWeCameFrom()
    {
        var context = await OpenAsync();

        // doc → work（親）→ 戻って doc → 進んで work。
        await context.ViewModel.GoFolderUpAsync();
        await context.ViewModel.GoFolderBackAsync();

        Assert.True(await context.ViewModel.GoFolderForwardAsync());

        Assert.Equal(@"C:\work", context.ViewModel.FolderPath);
        Assert.Equal(@"C:\work\doc", context.ViewModel.SelectedFolderRow?.Path);
    }

    [Fact]
    public async Task EnteringAFolder_LeavesTheSelectionAtTheTop()
    {
        var context = await OpenAsync();

        // 中へ入るときは直前の階層が親なので、一覧には無い。
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();

        Assert.Equal(@"C:\work\doc\sub", context.ViewModel.FolderPath);
        Assert.Equal(0, context.ViewModel.SelectedIndex);
        Assert.Equal(@"C:\work\doc\sub\slow", context.ViewModel.SelectedFolderRow?.Path);
    }

    [Fact]
    public async Task History_IsDroppedWhenThePanelCloses()
    {
        var context = await OpenAsync();
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();
        Assert.True(context.ViewModel.CanGoFolderBack);

        context.ViewModel.CloseFolderPanel();
        await context.ViewModel.PendingWorkForTesting;
        await context.ViewModel.OpenFolderPanelAsync();

        // 復元すると Alt+← が利用者の覚えていない場所へ飛ぶ。
        Assert.False(context.ViewModel.CanGoFolderBack);
    }

    // ---- 絞り込み----

    [Fact]
    public async Task Filter_AppliesToTheWholeLevel()
    {
        var context = Create();
        var entries = Enumerable.Range(1, 100)
            .Select(i => File(@"C:\work\doc", $"f{i:000}.txt"))
            .Append(File(@"C:\work\doc", "さがしもの.txt"))
            .ToArray();
        context.Enumerator.Add(@"C:\work\doc", entries);

        await context.ViewModel.SearchAsync();
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.OpenFolderPanelAsync();

        await FilterAsync(context, "さがしもの");

        // 一致した 1 件だけ。読み込み済みの 16 件の外にあっても出る。
        Assert.Single(context.ViewModel.FolderRows);
        Assert.Equal("さがしもの.txt", context.ViewModel.FolderRows[0].Name);
    }

    [Fact]
    public async Task Filter_WithNoMatches_IsDistinctFromAnEmptyFolder()
    {
        var context = await OpenAsync();

        await FilterAsync(context, "該当なし");

        // 「空」と「一致しない」で次にする操作が違う。
        Assert.Equal(FolderPanelStatus.NoMatches, context.ViewModel.FolderStatus);
    }

    [Fact]
    public async Task EmptyFolder_ReportsEmpty()
    {
        var context = await OpenAsync();
        context.Enumerator.Add(@"C:\work\doc\sub");

        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();

        Assert.Equal(FolderPanelStatus.Empty, context.ViewModel.FolderStatus);
    }

    [Fact]
    public async Task UnavailableFolder_ReportsFailure_AndKeepsThePanelOpen()
    {
        var context = await OpenAsync();
        context.Enumerator.Failing.Add(@"C:\work\doc\sub");

        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();

        Assert.Equal(FolderPanelStatus.Failed, context.ViewModel.FolderStatus);

        // **閉じない。**`Alt+←` で戻れる状態を残す。
        Assert.True(context.ViewModel.IsFolderPanelOpen);
    }

    // ---- 中止----

    [Fact]
    public async Task Escape_WhileLoading_CancelsAndCloses()
    {
        var context = await OpenAsync();
        context.Enumerator.Gate = new TaskCompletionSource();

        context.ViewModel.SelectedIndex = 0;
        var navigation = context.ViewModel.ActivateFolderRowAsync();

        Assert.Equal(FolderPanelStatus.Loading, context.ViewModel.FolderStatus);

        Assert.Equal(EscapeAction.ClosedFolderPanel, context.ViewModel.HandleEscape());
        await navigation;
        await context.ViewModel.PendingWorkForTesting;

        Assert.False(context.ViewModel.IsFolderPanelOpen);
    }

    [Fact]
    public async Task GoBack_WhileLoading_CancelsAndReturnsToThePreviousLevel()
    {
        var context = await OpenAsync();

        // 戻る先を作る（履歴: doc → sub）。
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();
        Assert.Equal(@"C:\work\doc\sub", context.ViewModel.FolderPath);

        // ここから先は返らない階層（0 = slow）。
        context.Enumerator.Gate = new TaskCompletionSource();
        context.ViewModel.SelectedIndex = 0;
        var navigation = context.ViewModel.ActivateFolderRowAsync();
        Assert.Equal(FolderPanelStatus.Loading, context.ViewModel.FolderStatus);

        // 遅い場所へ入ってしまったときに、待たずに抜ける手段が要る。
        // 中止は履歴を進めていないので、戻る先は 1 つ前の doc。
        context.Enumerator.Gate = null;
        Assert.True(await context.ViewModel.GoFolderBackAsync());
        await navigation;

        Assert.Equal(@"C:\work\doc", context.ViewModel.FolderPath);
        Assert.True(context.ViewModel.IsFolderPanelOpen);
    }

    // ---- `Ctrl+Enter`----

    [Fact]
    public async Task CtrlEnter_OnAFolder_OpensThatFolder()
    {
        var context = await OpenAsync();

        context.ViewModel.SelectedIndex = 0;
        var result = await context.ViewModel.OpenFolderRowInExplorerAsync();

        Assert.True(result?.Succeeded);

        // 一覧側は常に親フォルダだが、ここではそのフォルダを開く。
        var started = Assert.Single(context.Starter.Started);
        Assert.Equal(@"C:\work\doc\sub", started.FileName);
    }

    [Fact]
    public async Task CtrlEnter_OnAFile_OpensTheParentFolder()
    {
        var context = await OpenAsync();

        context.ViewModel.SelectedIndex = 1;
        var result = await context.ViewModel.OpenFolderRowInExplorerAsync();

        Assert.True(result?.Succeeded);

        var started = Assert.Single(context.Starter.Started);
        Assert.Equal("explorer.exe", started.FileName);
        Assert.Contains(@"C:\work\doc\memo.txt", started.Arguments, StringComparison.Ordinal);
    }

    // ---- 場所の保持----

    [Fact]
    public async Task Location_IsRememberedUntilEscape()
    {
        var context = await OpenAsync();
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();

        // Esc 以外で閉じた（ウィンドウが隠れた）状態を作る。
        context.ViewModel.CloseFolderPanel(forget: false);
        await context.ViewModel.PendingWorkForTesting;

        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.OpenFolderPanelAsync();

        Assert.Equal(@"C:\work\doc\sub", context.ViewModel.FolderPath);
    }

    [Fact]
    public async Task Location_IsDroppedByEscape()
    {
        var context = await OpenAsync();
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();

        Assert.Equal(EscapeAction.ClosedFolderPanel, context.ViewModel.HandleEscape());
        await context.ViewModel.PendingWorkForTesting;

        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.OpenFolderPanelAsync();

        Assert.Equal(@"C:\work\doc", context.ViewModel.FolderPath);
    }

    [Fact]
    public async Task Location_IsDroppedAfterOpeningAFile()
    {
        var context = await OpenAsync();
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();

        // sub の中のファイルを開く（0 = slow、1 = deep.txt）。
        context.ViewModel.SelectedIndex = 1;
        Assert.True((await context.ViewModel.ActivateFolderRowAsync())?.Succeeded);

        context.ViewModel.CloseFolderPanel(forget: false);
        await context.ViewModel.PendingWorkForTesting;
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.OpenFolderPanelAsync();

        // 検索キーワードを消すのと同じ扱い。
        Assert.Equal(@"C:\work\doc", context.ViewModel.FolderPath);
    }

    [Fact]
    public async Task Location_IsDroppedWhenTheSettingIsTurnedOff()
    {
        var context = await OpenAsync();
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();
        context.ViewModel.CloseFolderPanel(forget: false);
        await context.ViewModel.PendingWorkForTesting;

        context.ViewModel.ApplyFolderPanelSettings(new FolderPanelSettings { KeepLocation = false });

        // オンへ戻しても復活しない。切ったつもりの機能が生き返って見える。
        context.ViewModel.ApplyFolderPanelSettings(new FolderPanelSettings { KeepLocation = true });

        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.OpenFolderPanelAsync();

        Assert.Equal(@"C:\work\doc", context.ViewModel.FolderPath);
    }

    // ---- 隠し項目----

    [Fact]
    public async Task HiddenItems_ToggleDoesNotReEnumerate()
    {
        var context = Create();
        context.Enumerator.Add(
            @"C:\work\doc",
            File(@"C:\work\doc", "memo.txt"),
            File(@"C:\work\doc", "desktop.ini", hidden: true));

        await context.ViewModel.SearchAsync();
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.OpenFolderPanelAsync();

        var calls = context.Enumerator.Calls;
        Assert.Single(context.ViewModel.FolderRows);

        context.ViewModel.ApplyFolderPanelSettings(new FolderPanelSettings { ShowHiddenItems = true });

        // **属性は列挙の時点で持っている。**読み直すとチェックボックス 1 つが数秒の待ちになる。
        Assert.Equal(calls, context.Enumerator.Calls);
        Assert.Equal(2, context.ViewModel.FolderRows.Count);
    }

    // ---- `Esc` の段 ----

    [Fact]
    public async Task Escape_ClearsTheFilterBeforeClosingThePanel()
    {
        var context = await OpenAsync();
        context.ViewModel.ApplyGeneralSettings(new GeneralSettings { ClearSearchTextWithEscape = true });
        await FilterAsync(context, "memo");

        Assert.Equal(EscapeAction.ClearedSearchText, context.ViewModel.HandleEscape());

        // キーワードの消去も入力として扱われるので、デバウンスを進めないと終わらない。
        context.Time.Advance(MainViewModel.DebounceInterval);
        await context.ViewModel.PendingWorkForTesting;
        Assert.True(context.ViewModel.IsFolderPanelOpen);

        Assert.Equal(EscapeAction.ClosedFolderPanel, context.ViewModel.HandleEscape());
        await context.ViewModel.PendingWorkForTesting;
        Assert.False(context.ViewModel.IsFolderPanelOpen);
    }

    [Fact]
    public async Task Close_RestoresTheRecentFilesList()
    {
        var context = await OpenAsync();

        context.ViewModel.CloseFolderPanel();
        await context.ViewModel.PendingWorkForTesting;

        Assert.False(context.ViewModel.IsFolderPanelOpen);
        Assert.Empty(context.ViewModel.FolderRows);
        Assert.Equal(2, context.ViewModel.Results.Count);
    }

    [Fact]
    public async Task Close_RestoresTheSelectionFromWhenThePanelOpened()
    {
        var context = Create();
        await context.ViewModel.SearchAsync();

        // 先頭以外を選んでから開く。
        context.ViewModel.SelectedIndex = 1;
        var expected = context.ViewModel.SelectedItem?.TargetPathKey;
        await context.ViewModel.OpenFolderPanelAsync();

        // パネルの中で選択を動かしても、閉じたら開いたときの対象へ戻る。
        context.ViewModel.SelectedIndex = 1;
        context.ViewModel.CloseFolderPanel();
        await context.ViewModel.PendingWorkForTesting;

        Assert.Equal(expected, context.ViewModel.SelectedItem?.TargetPathKey);
        Assert.Equal(1, context.ViewModel.SelectedIndex);
    }

    [Fact]
    public async Task Close_RestoresASelectionBeyondTheFirstPage()
    {
        // **追加読み込みで出した行を選んでから開く**。
        // 閉じたときの検索は最初のページ（10 件）しか返さないので、11 件目以降は
        // 見つからずに先頭へ落ちていた。
        var context = Create();
        context.Repository.Seed(
            [.. Enumerable.Range(1, 25).Select(i => $@"C:\work\doc\file{i:D2}.txt")]);

        await context.ViewModel.SearchAsync();
        await context.ViewModel.LoadMoreAsync();
        Assert.Equal(25, context.ViewModel.Results.Count);

        context.ViewModel.SelectedIndex = 15;
        var expected = context.ViewModel.SelectedItem?.TargetPathKey;
        await context.ViewModel.OpenFolderPanelAsync();

        var restored = 0;
        context.ViewModel.SelectionRestored += () => restored++;

        context.ViewModel.CloseFolderPanel();
        await context.ViewModel.PendingWorkForTesting;

        Assert.Equal(expected, context.ViewModel.SelectedItem?.TargetPathKey);
        Assert.Equal(15, context.ViewModel.SelectedIndex);

        // 画面がその行まで送れるように知らせる（送らないと選択が画面の外に隠れる）。
        Assert.Equal(1, restored);
    }

    [Fact]
    public async Task Close_DoesNotLoadBeyondWhatWasLoadedWhenTheTargetIsGone()
    {
        // 対象が消えていたら、開いたときに読んでいた件数より先は読みに行かない。
        var context = Create();
        context.Repository.Seed(
            [.. Enumerable.Range(1, 25).Select(i => $@"C:\work\doc\file{i:D2}.txt")]);

        await context.ViewModel.SearchAsync();
        context.ViewModel.SelectedIndex = 5;
        await context.ViewModel.OpenFolderPanelAsync();

        // パネルを出している間に対象が消えた。
        context.Repository.Seed(
            [.. Enumerable.Range(1, 25).Where(i => i != 6).Select(i => $@"C:\work\doc\file{i:D2}.txt")]);

        context.ViewModel.CloseFolderPanel();
        await context.ViewModel.PendingWorkForTesting;

        Assert.Equal(10, context.ViewModel.Results.Count);
        Assert.Equal(0, context.ViewModel.SelectedIndex);
    }

    [Fact]
    public async Task Open_ClearsTheSearchTextAndCloseBringsItBack()
    {
        var context = Create();
        await FilterAsync(context, "memo");
        Assert.Single(context.ViewModel.Results);

        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.OpenFolderPanelAsync();

        // 開いたら入力欄はこの階層の絞り込みへ変わる（要件）。
        Assert.Equal(string.Empty, context.ViewModel.SearchText);

        context.ViewModel.CloseFolderPanel();
        await context.ViewModel.PendingWorkForTesting;

        // **消したのはこちらの都合なので、閉じたら返す**。
        Assert.Equal("memo", context.ViewModel.SearchText);

        // 一覧も開く前の絞り込みへ戻る。
        Assert.Single(context.ViewModel.Results);
        Assert.Equal(@"C:\work\doc\memo.txt", context.ViewModel.SelectedItem?.TargetPath);
    }

    [Fact]
    public async Task Close_RestoresTheSelectionWhenAKeywordIsAlsoRestored()
    {
        // **絞り込みが効いている状態で、先頭以外を選んでから開く。**
        // 一致が 1 件だけだと「先頭へ戻った」と見分けが付かないので 3 件にする。
        var context = Create();
        context.Repository.Seed(
            @"C:\work\doc\memo1.txt", @"C:\work\doc\memo2.txt", @"C:\work\doc\memo3.txt");

        await FilterAsync(context, "memo");
        Assert.Equal(3, context.ViewModel.Results.Count);

        context.ViewModel.SelectedIndex = 2;
        var expected = context.ViewModel.SelectedItem?.TargetPathKey;
        await context.ViewModel.OpenFolderPanelAsync();

        context.ViewModel.CloseFolderPanel();
        await context.ViewModel.PendingWorkForTesting;

        Assert.Equal("memo", context.ViewModel.SearchText);
        Assert.Equal(3, context.ViewModel.Results.Count);
        Assert.Equal(expected, context.ViewModel.SelectedItem?.TargetPathKey);
        Assert.Equal(2, context.ViewModel.SelectedIndex);
    }

    [Fact]
    public async Task Close_LeavesTheSearchTextEmptyWhenItWasEmpty()
    {
        var context = await OpenAsync();

        context.ViewModel.CloseFolderPanel();
        await context.ViewModel.PendingWorkForTesting;

        Assert.Equal(string.Empty, context.ViewModel.SearchText);
        Assert.Equal(2, context.ViewModel.Results.Count);
    }

    [Fact]
    public async Task Close_DoesNotBringBackTheFolderFilter()
    {
        var context = Create();
        await FilterAsync(context, "memo");
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.OpenFolderPanelAsync();

        // パネルの中で打った絞り込みは、この階層のためのもの。持ち帰らない。
        await FilterAsync(context, "sub");

        context.ViewModel.CloseFolderPanel();
        await context.ViewModel.PendingWorkForTesting;

        Assert.Equal("memo", context.ViewModel.SearchText);
    }

    [Fact]
    public async Task Close_KeepsTheSearchSelectionWhenTheTargetIsGone()
    {
        var context = Create();
        await context.ViewModel.SearchAsync();
        context.ViewModel.SelectedIndex = 1;
        await context.ViewModel.OpenFolderPanelAsync();

        // 開いている間に対象が消えた。**消えたものは選べない。**検索が置いた選択のままにする。
        context.Repository.Seed(@"C:\work\doc\memo.txt");

        context.ViewModel.CloseFolderPanel();
        await context.ViewModel.PendingWorkForTesting;

        Assert.Equal(0, context.ViewModel.SelectedIndex);
    }

    // ---- 選択の移動 ----

    [Fact]
    public async Task MoveSelection_WalksTheFolderRowsWhileOpen()
    {
        var context = await OpenAsync();

        // 開いた直後は Recent で選んでいた対象が選ばれているので、
        // 起点を明示してから動かす。
        context.ViewModel.SelectedIndex = 0;

        context.ViewModel.MoveSelection(1);
        Assert.Equal(1, context.ViewModel.SelectedIndex);

        context.ViewModel.MoveSelection(10);
        Assert.Equal(context.ViewModel.FolderRows.Count - 1, context.ViewModel.SelectedIndex);
    }

    // ---- ツールバー----

    [Fact]
    public async Task Toolbar_ReflectsWhatCanBePressed()
    {
        var context = await OpenAsync();

        // 開いた直後は履歴が空。**ボタンは残したまま淡くする**ので、
        // 画面側はこの値を IsEnabled に写すだけでよい。
        Assert.False(context.ViewModel.CanGoFolderBack);
        Assert.False(context.ViewModel.CanGoFolderForward);
        Assert.True(context.ViewModel.CanGoFolderUp);
        Assert.True(context.ViewModel.CanUseFolderPath);

        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();

        Assert.True(context.ViewModel.CanGoFolderBack);
        Assert.False(context.ViewModel.CanGoFolderForward);

        await context.ViewModel.GoFolderBackAsync();
        Assert.True(context.ViewModel.CanGoFolderForward);
    }

    [Fact]
    public void Toolbar_IsUnusableWhileThePanelIsClosed()
    {
        var context = Create();

        Assert.False(context.ViewModel.CanGoFolderUp);
        Assert.False(context.ViewModel.CanUseFolderPath);
    }

    [Fact]
    public async Task Toolbar_OpensTheDisplayedLevelInExplorer()
    {
        var context = await OpenAsync();

        // **対象は選択している行ではなく、いま表示している階層**。
        // ここでは sub を選んでいるが、開くのは doc。
        context.ViewModel.SelectedIndex = 0;
        var result = await context.ViewModel.OpenCurrentFolderInExplorerAsync();

        Assert.True(result?.Succeeded);

        var started = Assert.Single(context.Starter.Started);
        Assert.Equal(@"C:\work\doc", started.FileName);
    }

    [Fact]
    public async Task Toolbar_OpeningTheLevelDoesNotHideTheWindow()
    {
        var context = await OpenAsync();
        var hidden = false;
        context.ViewModel.HideRequested += () => hidden = true;

        await context.ViewModel.OpenCurrentFolderInExplorerAsync();

        // 閉じるのはファイルを開いたときだけ（要件）。たどっている途中で消えては困る。
        Assert.False(hidden);
        Assert.True(context.ViewModel.IsFolderPanelOpen);
    }

    // ---- パスのコピー----

    [Fact]
    public async Task CopyPath_WritesTheFullPathAndShowsANotice()
    {
        var context = await OpenAsync();

        Assert.True(context.ViewModel.CopyFolderPath());

        // **省略前のパス全体。**画面の「C:\ … \doc」ではない。
        Assert.Equal(@"C:\work\doc", context.Clipboard.Text);
        Assert.Equal(Messages.FolderPathCopied, context.ViewModel.FolderNotice);
    }

    [Fact]
    public async Task CopyPath_NoticeDisappearsAfterThreeSeconds()
    {
        var context = await OpenAsync();
        context.ViewModel.CopyFolderPath();

        // 経過は TimeProvider で進める。実時間では待たない。
        context.Time.Advance(MainViewModel.FolderNoticeDuration);
        await context.ViewModel.PendingWorkForTesting;

        Assert.Null(context.ViewModel.FolderNotice);
    }

    [Fact]
    public async Task CopyPath_NoticeStaysUntilTheTimeIsUp()
    {
        var context = await OpenAsync();
        context.ViewModel.CopyFolderPath();

        context.Time.Advance(MainViewModel.FolderNoticeDuration - TimeSpan.FromMilliseconds(1));

        Assert.Equal(Messages.FolderPathCopied, context.ViewModel.FolderNotice);
    }

    [Fact]
    public async Task CopyPath_FailureIsReportedInTheSamePlace()
    {
        var context = await OpenAsync();
        context.Clipboard.Fails = true;

        Assert.False(context.ViewModel.CopyFolderPath());

        // 理由は文面に入れない。利用者にできるのは押し直すことだけ。
        Assert.Equal(Messages.FolderPathCopyFailed, context.ViewModel.FolderNotice);
    }

    [Fact]
    public async Task CopyPath_NoticeIsClearedWhenTheLevelChanges()
    {
        var context = await OpenAsync();
        context.ViewModel.CopyFolderPath();

        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();

        // **件数が変わったのに古い知らせが残ると、どちらの階層の話か読めない**。
        Assert.Null(context.ViewModel.FolderNotice);
    }

    [Fact]
    public async Task CopyPath_NoticeIsClearedWhenThePanelCloses()
    {
        var context = await OpenAsync();
        context.ViewModel.CopyFolderPath();

        context.ViewModel.CloseFolderPanel();
        await context.ViewModel.PendingWorkForTesting;

        Assert.Null(context.ViewModel.FolderNotice);
    }

    [Fact]
    public async Task CopyPath_PressedTwice_KeepsTheSecondNotice()
    {
        var context = await OpenAsync();

        context.ViewModel.CopyFolderPath();

        // 1 回目の予約が時間切れになる直前に押し直す。
        context.Time.Advance(MainViewModel.FolderNoticeDuration - TimeSpan.FromMilliseconds(1));
        context.ViewModel.CopyFolderPath();

        // **先の予約が後の知らせを消さない。**取り消してから出し直している。
        context.Time.Advance(TimeSpan.FromMilliseconds(2));
        Assert.Equal(Messages.FolderPathCopied, context.ViewModel.FolderNotice);

        context.Time.Advance(MainViewModel.FolderNoticeDuration);
        await context.ViewModel.PendingWorkForTesting;
        Assert.Null(context.ViewModel.FolderNotice);
    }

    [Fact]
    public void CopyPath_DoesNothingWhileThePanelIsClosed()
    {
        var context = Create();

        Assert.False(context.ViewModel.CopyFolderPath());
        Assert.Null(context.ViewModel.FolderNotice);
        Assert.Null(context.Clipboard.Text);
    }

    // ---- 選択している行のパス----

    [Fact]
    public async Task CopySelectedPath_WritesTheRowPath()
    {
        var context = await OpenAsync();

        // 0 = sub（フォルダ）、1 = memo.txt。**階層ではなく行のパス**が写る。
        context.ViewModel.SelectedIndex = 1;

        Assert.True(context.ViewModel.CopySelectedFolderRowPath());

        Assert.Equal(@"C:\work\doc\memo.txt", context.Clipboard.Text);
        Assert.Equal(Messages.FolderPathCopied, context.ViewModel.FolderNotice);
    }

    [Fact]
    public async Task CopySelectedPath_WorksForAFolderRow()
    {
        var context = await OpenAsync();
        context.ViewModel.SelectedIndex = 0;

        Assert.True(context.ViewModel.CopySelectedFolderRowPath());

        Assert.Equal(@"C:\work\doc\sub", context.Clipboard.Text);
    }

    [Fact]
    public async Task CopySelectedPath_IsDistinctFromTheLevelPath()
    {
        var context = await OpenAsync();
        context.ViewModel.SelectedIndex = 1;

        context.ViewModel.CopyFolderPath();
        Assert.Equal(@"C:\work\doc", context.Clipboard.Text);

        context.ViewModel.CopySelectedFolderRowPath();
        Assert.Equal(@"C:\work\doc\memo.txt", context.Clipboard.Text);
    }

    [Fact]
    public async Task CopySelectedPath_ReportsFailure()
    {
        var context = await OpenAsync();
        context.Clipboard.Fails = true;
        context.ViewModel.SelectedIndex = 1;

        Assert.False(context.ViewModel.CopySelectedFolderRowPath());

        Assert.Equal(Messages.FolderPathCopyFailed, context.ViewModel.FolderNotice);
    }

    [Fact]
    public async Task CopySelectedPath_NoticeDisappearsAfterThreeSeconds()
    {
        var context = await OpenAsync();
        context.ViewModel.SelectedIndex = 1;
        context.ViewModel.CopySelectedFolderRowPath();

        context.Time.Advance(MainViewModel.FolderNoticeDuration);
        await context.ViewModel.PendingWorkForTesting;

        Assert.Null(context.ViewModel.FolderNotice);
    }

    [Fact]
    public async Task CopySelectedPath_DoesNothingWithoutASelection()
    {
        // 空のフォルダでは選択が無い。
        var context = await OpenAsync();
        context.Enumerator.Add(@"C:\work\doc\sub");
        context.ViewModel.SelectedIndex = 0;
        await context.ViewModel.ActivateFolderRowAsync();

        Assert.Equal(FolderPanelStatus.Empty, context.ViewModel.FolderStatus);
        Assert.False(context.ViewModel.CopySelectedFolderRowPath());
        Assert.Null(context.Clipboard.Text);
    }

    [Fact]
    public void CopySelectedPath_DoesNothingWhileThePanelIsClosed()
    {
        var context = Create();

        Assert.False(context.ViewModel.CopySelectedFolderRowPath());
        Assert.Null(context.Clipboard.Text);
    }
}
