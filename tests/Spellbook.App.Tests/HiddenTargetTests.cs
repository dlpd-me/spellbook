using System.Diagnostics;
using Spellbook.App.ViewModels;
using Spellbook.Core.Domain;
using Spellbook.Core.Search;
using Spellbook.Platform.Windows.Shell;
using Spellbook.Tests.Shared;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>
/// 詳細パネルからの非表示の操作。
/// </summary>
public sealed class HiddenTargetTests
{
    private sealed class StubProbe : ITargetExistenceProbe
    {
        public ExistenceResult Check(string targetPath, TargetKind kind) => ExistenceResult.Exists;
    }

    private sealed class StubStarter : IProcessStarter
    {
        public void Start(ProcessStartInfo startInfo)
        {
        }
    }

    private const string Target = @"C:\work\report.docx";
    private const string Parent = @"C:\work\";

    private static readonly DateTimeOffset At = new(2026, 8, 19, 12, 0, 0, TimeSpan.FromHours(9));

    private static RecentEntry Entry(string targetPath) =>
        new()
        {
            ShortcutCreatedDate = 20260819,
            TargetPathKey = targetPath.ToLowerInvariant(),
            TargetPath = targetPath,
            DisplayName = Core.Text.TextNormalizer.GetDisplayName(targetPath),
            DisplayNameKey = string.Empty,
            TargetKind = TargetKind.File,
            ShortcutPath = @"C:\Recent\report.lnk",
            ShortcutCreatedAt = At,
            ShortcutModifiedAt = At,
            LastUsedAt = At,
            LastUsedDate = 20260819,
            LastSyncedAt = At,
        };

    private static TargetDetail Detail(string targetPath = Target)
    {
        var entry = Entry(targetPath);

        return new TargetDetail
        {
            Latest = entry,
            RecentShortcuts = [entry],
            TotalShortcutCount = 1,
            OldestUsedAt = entry.LastUsedAt,
        };
    }

    private static (MainViewModel ViewModel, FakeRepository Repository, FakeHiddenRuleRepository Hidden) Create(
        string targetPath = Target)
    {
        var repository = new FakeRepository { DetailToReturn = Detail(targetPath) };
        repository.Seed(targetPath);

        var hidden = new FakeHiddenRuleRepository();

        var viewModel = new MainViewModel(
            repository,
            new ShellLauncher(new StubProbe(), new StubStarter()),
            new ManualTimeProvider(),
            logger: null,
            inspector: new FakeTargetInspector(),
            hiddenRules: hidden);

        return (viewModel, repository, hidden);
    }

    private static async Task<(MainViewModel ViewModel, FakeRepository Repository, FakeHiddenRuleRepository Hidden)>
        OpenAsync(string targetPath = Target)
    {
        var context = Create(targetPath);
        await context.ViewModel.SearchAsync();
        await context.ViewModel.OpenDetailAsync();
        return context;
    }

    // ---- ボタンの出し分け----

    [Fact]
    public async Task VisibleTarget_OffersAddingOnly()
    {
        var (viewModel, _, _) = await OpenAsync();

        Assert.False(viewModel.IsDetailHidden);
        Assert.True(viewModel.CanHideDetail);
        Assert.False(viewModel.CanUnhideDetail);
    }

    /// <summary>隠れているものをさらに隠す操作は出さない。押し間違いの元になる。</summary>
    [Fact]
    public async Task HiddenTarget_OffersRemovingOnly()
    {
        var (viewModel, _, _) = await OpenAsync();
        await viewModel.HideDetailTargetAsync();

        Assert.True(viewModel.IsDetailHidden);
        Assert.False(viewModel.CanHideDetail);
        Assert.True(viewModel.CanUnhideDetail);
    }

    [Fact]
    public void ClosedPanel_OffersNothing()
    {
        var (viewModel, _, _) = Create();

        Assert.False(viewModel.CanHideDetail);
        Assert.False(viewModel.CanUnhideDetail);
    }

    /// <summary>読み取り専用では書き込みを一切行わない。</summary>
    [Fact]
    public async Task ReadOnly_OffersNothing()
    {
        var (viewModel, _, hidden) = Create();
        viewModel.IsReadOnly = true;
        await viewModel.SearchAsync();
        await viewModel.OpenDetailAsync();

        Assert.False(viewModel.CanHideDetail);
        Assert.False(viewModel.CanUnhideDetail);
        Assert.False(await viewModel.HideDetailTargetAsync());
        Assert.Empty(hidden.Added);
    }

    /// <summary>指定を渡していなければ非表示の操作を出さない。</summary>
    [Fact]
    public async Task WithoutRepository_OffersNothing()
    {
        var repository = new FakeRepository { DetailToReturn = Detail() };
        repository.Seed(Target);

        var viewModel = new MainViewModel(
            repository,
            new ShellLauncher(new StubProbe(), new StubStarter()),
            new ManualTimeProvider(),
            logger: null,
            inspector: new FakeTargetInspector());

        await viewModel.SearchAsync();
        await viewModel.OpenDetailAsync();

        Assert.False(viewModel.CanHideDetail);
        Assert.False(viewModel.CanUnhideDetail);
    }

    // ---- 追加 ----

    [Fact]
    public async Task HideTarget_AddsAnExactRuleForTheTargetPath()
    {
        var (viewModel, _, hidden) = await OpenAsync();

        Assert.True(await viewModel.HideDetailTargetAsync());

        var (path, scope) = Assert.Single(hidden.Added);
        Assert.Equal(Target, path);
        Assert.Equal(HiddenScope.Exact, scope);
    }

    [Fact]
    public async Task HideParent_AddsASubtreeRuleForTheParentFolder()
    {
        var (viewModel, _, hidden) = await OpenAsync();

        Assert.Equal(Parent, viewModel.DetailParentPath);
        Assert.True(await viewModel.HideDetailParentAsync());

        var (path, scope) = Assert.Single(hidden.Added);
        Assert.Equal(Parent, path);
        Assert.Equal(HiddenScope.Subtree, scope);
    }

    /// <summary>ルート自身には親が無い。押しても空振りさせる。</summary>
    [Fact]
    public async Task HideParent_DoesNothingWhenThereIsNoParent()
    {
        var (viewModel, _, hidden) = await OpenAsync(@"C:\");

        Assert.Null(viewModel.DetailParentPath);
        Assert.False(await viewModel.HideDetailParentAsync());
        Assert.Empty(hidden.Added);
    }

    /// <summary>追加すると一覧を読み直す。非表示にした対象は既定の一覧から消える。</summary>
    [Fact]
    public async Task Hide_ReloadsTheResults()
    {
        var (viewModel, repository, _) = await OpenAsync();
        var before = repository.Queries.Count;

        await viewModel.HideDetailTargetAsync();

        Assert.True(repository.Queries.Count > before);
        Assert.False(viewModel.IsPreloaded);
    }

    [Fact]
    public async Task Hide_ReportsFailureWithoutChangingState()
    {
        var (viewModel, _, hidden) = await OpenAsync();
        hidden.ThrowOnAdd = new InvalidOperationException("書けません");

        Assert.False(await viewModel.HideDetailTargetAsync());

        Assert.False(viewModel.IsDetailHidden);
        Assert.Equal(Messages.HiddenRuleAddFailure, viewModel.StatusMessage);
    }

    // ---- 理由の表示と解除 ----

    [Fact]
    public async Task HiddenTarget_ExposesTheRuleThatCoversIt()
    {
        var (viewModel, _, _) = await OpenAsync();
        await viewModel.HideDetailParentAsync();

        var rule = Assert.IsType<HiddenRule>(viewModel.DetailHiddenBy);
        Assert.Equal(HiddenScope.Subtree, rule.Scope);
        Assert.Equal(Parent, rule.Path);
    }

    /// <summary>
    /// 複数該当したら、より広い <c>Subtree</c> を理由として出す。狭いほうを解除しても
    /// 隠れたままで、押しても表示が変わらないため。
    /// </summary>
    [Fact]
    public async Task MultipleRules_ReportsTheWiderOne()
    {
        var (viewModel, _, hidden) = await OpenAsync();
        await hidden.AddAsync(Target, HiddenScope.Exact);
        await hidden.AddAsync(Parent, HiddenScope.Subtree);

        // 取り直すために開き直す。
        await viewModel.OpenDetailAsync();

        Assert.Equal(HiddenScope.Subtree, viewModel.DetailHiddenBy!.Scope);
    }

    [Fact]
    public async Task Unhide_RemovesTheRuleAndRestoresVisibility()
    {
        var (viewModel, _, hidden) = await OpenAsync();
        await viewModel.HideDetailTargetAsync();
        var ruleId = viewModel.DetailHiddenBy!.Id;

        Assert.True(await viewModel.UnhideDetailAsync());

        Assert.Equal(ruleId, Assert.Single(hidden.Removed));
        Assert.False(viewModel.IsDetailHidden);
        Assert.True(viewModel.CanHideDetail);
    }

    /// <summary>
    /// 残った指定で隠れたままになる場合、表示は「非表示」のまま変わらない。
    /// 解除したのに何も起きていないように見えないよう、理由だけが入れ替わる。
    /// </summary>
    [Fact]
    public async Task Unhide_KeepsHiddenWhenAnotherRuleStillCovers()
    {
        var (viewModel, _, hidden) = await OpenAsync();
        await hidden.AddAsync(Target, HiddenScope.Exact);
        await hidden.AddAsync(Parent, HiddenScope.Subtree);
        await viewModel.OpenDetailAsync();

        Assert.True(await viewModel.UnhideDetailAsync());

        Assert.True(viewModel.IsDetailHidden);
        Assert.Equal(HiddenScope.Exact, viewModel.DetailHiddenBy!.Scope);
    }

    [Fact]
    public async Task Unhide_ReportsFailureWithoutChangingState()
    {
        var (viewModel, _, hidden) = await OpenAsync();
        await viewModel.HideDetailTargetAsync();
        hidden.ThrowOnRemove = new InvalidOperationException("書けません");

        Assert.False(await viewModel.UnhideDetailAsync());

        Assert.True(viewModel.IsDetailHidden);
        Assert.Equal(Messages.HiddenRuleRemoveFailure, viewModel.StatusMessage);
    }

    [Fact]
    public async Task CloseDetail_ClearsTheHiddenState()
    {
        var (viewModel, _, _) = await OpenAsync();
        await viewModel.HideDetailTargetAsync();

        Assert.True(viewModel.CloseDetail());

        Assert.Null(viewModel.DetailHiddenBy);
        Assert.False(viewModel.IsDetailHidden);
    }

    // ---- 検索条件（既定は非表示を除く）----

    [Fact]
    public async Task Search_UsesVisibleOnlyByDefault()
    {
        var (viewModel, repository, _) = Create();

        await viewModel.SearchAsync();

        Assert.Equal(VisibilityFilter.VisibleOnly, repository.Queries[^1].Visibility);
    }

    [Fact]
    public async Task Search_PassesRevealThrough()
    {
        var repository = new FakeRepository { DetailToReturn = Detail() };
        repository.Seed(Target);

        // 入力からの検索はデバウンスを挟むので、時計を手で進めて確定させる。
        var time = new ManualTimeProvider();
        var viewModel = new MainViewModel(
            repository,
            new ShellLauncher(new StubProbe(), new StubStarter()),
            time,
            logger: null,
            inspector: new FakeTargetInspector(),
            hiddenRules: new FakeHiddenRuleRepository());

        viewModel.OnSearchTextChanged("/reveal");
        time.Advance(MainViewModel.DebounceInterval);
        await viewModel.PendingWorkForTesting;

        Assert.Equal(VisibilityFilter.HiddenOnly, repository.Queries[^1].Visibility);
    }
}
