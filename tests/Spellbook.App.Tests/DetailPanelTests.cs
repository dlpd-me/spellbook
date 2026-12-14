using System.Diagnostics;
using Spellbook.App.ViewModels;
using Spellbook.Core.Domain;
using Spellbook.Platform.Windows.Shell;
using Spellbook.Tests.Shared;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>詳細パネルの状態遷移。</summary>
public sealed class DetailPanelTests
{
    /// <summary>「開く」の経路は使わないので、常に成功を返すだけの実装で足りる。</summary>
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

    private const string Target = @"C:\a\1.txt";

    private static TargetDetail Detail(
        string targetPath = Target,
        TargetKind kind = TargetKind.File,
        int total = 1)
    {
        var entry = Entry(targetPath, kind);

        return new TargetDetail
        {
            Latest = entry,
            RecentShortcuts = [entry],
            TotalShortcutCount = total,
            OldestUsedAt = entry.LastUsedAt,
        };
    }

    private static RecentEntry Entry(string targetPath, TargetKind kind) =>
        new()
        {
            ShortcutCreatedDate = 20260809,
            TargetPathKey = targetPath.ToLowerInvariant(),
            TargetPath = targetPath,
            DisplayName = Spellbook.Core.Text.TextNormalizer.GetDisplayName(targetPath),
            DisplayNameKey = string.Empty,
            TargetKind = kind,
            ShortcutPath = @"C:\Recent\1.txt.lnk",
            ShortcutCreatedAt = new DateTimeOffset(2026, 8, 9, 12, 0, 0, TimeSpan.FromHours(9)),
            ShortcutModifiedAt = new DateTimeOffset(2026, 8, 9, 12, 0, 0, TimeSpan.FromHours(9)),
            LastUsedAt = new DateTimeOffset(2026, 8, 9, 12, 0, 0, TimeSpan.FromHours(9)),
            LastUsedDate = 20260809,
            LastSyncedAt = new DateTimeOffset(2026, 8, 9, 12, 0, 0, TimeSpan.FromHours(9)),
        };

    private static (MainViewModel ViewModel, FakeRepository Repository, FakeTargetInspector Inspector) Create(
        TargetDetail? detail = null)
    {
        var repository = new FakeRepository { DetailToReturn = detail ?? Detail() };
        repository.Seed(Target, @"C:\a\2.txt");

        var inspector = new FakeTargetInspector();
        var viewModel = new MainViewModel(
            repository,
            new ShellLauncher(new StubProbe(), new StubStarter()),
            new ManualTimeProvider(),
            logger: null,
            inspector: inspector);

        return (viewModel, repository, inspector);
    }

    [Fact]
    public async Task Open_DoesNothingWithoutASelection()
    {
        // 結果 0 件のときは空振り。エラーも音も出さない。
        var repository = new FakeRepository();
        var viewModel = new MainViewModel(
            repository,
            new ShellLauncher(new StubProbe(), new StubStarter()),
            new ManualTimeProvider(),
            logger: null,
            inspector: new FakeTargetInspector());

        Assert.False(await viewModel.OpenDetailAsync());
        Assert.False(viewModel.IsDetailOpen);
    }

    [Fact]
    public async Task Open_ShowsTheSelectedTarget()
    {
        var (viewModel, repository, _) = Create();
        await viewModel.SearchAsync();

        Assert.True(await viewModel.OpenDetailAsync());

        Assert.True(viewModel.IsDetailOpen);
        Assert.Equal(Target, viewModel.Detail!.Latest.TargetPath);
        Assert.Equal(Target.ToLowerInvariant(), Assert.Single(repository.DetailRequests));
    }

    [Fact]
    public async Task Open_InspectsExactlyOneTarget()
    {
        // 確認は 1 件だけ。集約元や前後の行は見ない。
        var (viewModel, _, inspector) = Create();
        await viewModel.SearchAsync();

        await viewModel.OpenDetailAsync();

        var call = Assert.Single(inspector.Calls);
        Assert.Equal(Target, call.TargetPath);
        Assert.Equal(TargetKind.File, call.Kind);
    }

    [Fact]
    public async Task Open_ExposesTheSizeFromTheInspection()
    {
        var (viewModel, _, inspector) = Create();
        inspector.Result = new TargetInspection(ExistenceResult.Exists, 49357);
        await viewModel.SearchAsync();

        await viewModel.OpenDetailAsync();

        Assert.Equal(49357, viewModel.DetailInspection!.SizeBytes);
        Assert.Equal(ExistenceResult.Exists, viewModel.DetailInspection.Existence);
    }

    [Fact]
    public async Task Open_WritesTheLinkStateForTheWholeTargetPath()
    {
        // 同じ対象パスのレコードすべてへ及ぼす。
        var (viewModel, repository, inspector) = Create();
        inspector.Result = new TargetInspection(ExistenceResult.Missing, null);
        await viewModel.SearchAsync();

        await viewModel.OpenDetailAsync();

        var update = Assert.Single(repository.LinkStateUpdates);
        Assert.Equal(Target.ToLowerInvariant(), update.PathKey);
        Assert.Equal(LinkState.Missing, update.State);
    }

    [Fact]
    public async Task Open_LeavesTheStateAloneWhenTheTargetIsUnreachable()
    {
        // 切断された共有フォルダで一斉に Missing にしない。
        var (viewModel, repository, inspector) = Create();
        inspector.Result = TargetInspection.Inaccessible;
        await viewModel.SearchAsync();

        await viewModel.OpenDetailAsync();

        Assert.Empty(repository.LinkStateUpdates);
        Assert.Equal(ExistenceResult.Inaccessible, viewModel.DetailInspection!.Existence);
    }

    [Fact]
    public async Task Open_DoesNotWriteInReadOnlyMode()
    {
        var (viewModel, repository, _) = Create();
        viewModel.IsReadOnly = true;
        await viewModel.SearchAsync();

        await viewModel.OpenDetailAsync();

        Assert.Empty(repository.LinkStateUpdates);
    }

    [Fact]
    public async Task Close_ReportsWhetherItHadAnythingToClose()
    {
        // Esc のスタック。false のときは次の段へ渡す。
        var (viewModel, _, _) = Create();
        await viewModel.SearchAsync();

        Assert.False(viewModel.CloseDetail());

        await viewModel.OpenDetailAsync();

        Assert.True(viewModel.CloseDetail());
        Assert.False(viewModel.IsDetailOpen);
        Assert.Null(viewModel.Detail);
        Assert.Null(viewModel.DetailInspection);
        Assert.False(viewModel.CloseDetail());
    }

    [Fact]
    public async Task Open_KeepsTheSelection()
    {
        // 閉じたときに同じ行が選ばれている。
        var (viewModel, _, _) = Create();
        await viewModel.SearchAsync();
        viewModel.MoveSelection(1);
        var selected = viewModel.SelectedIndex;

        await viewModel.OpenDetailAsync();
        viewModel.CloseDetail();

        Assert.Equal(selected, viewModel.SelectedIndex);
    }

    [Fact]
    public async Task Open_WhileOpen_SwapsTheContentWithoutClosing()
    {
        // ↓ → Ctrl+→ → ↓ → Ctrl+→ で隣を続けて確かめられるようにする。
        var (viewModel, repository, inspector) = Create();
        await viewModel.SearchAsync();

        await viewModel.OpenDetailAsync();
        Assert.True(viewModel.IsDetailOpen);

        // **一度でも閉じたら失敗。**アニメーションを切っている環境では、
        // 閉じた瞬間に一覧が見えてちらつく。
        var closed = false;
        viewModel.PropertyChanged += (_, _) => closed |= !viewModel.IsDetailOpen;

        // 一覧側で選択を動かしてから押し直す。
        viewModel.MoveSelection(1);
        repository.DetailToReturn = Detail(@"C:\a\2.txt");

        Assert.True(await viewModel.OpenDetailAsync());

        Assert.False(closed);
        Assert.Equal(@"C:\a\2.txt", viewModel.Detail!.Latest.TargetPath);
        Assert.Equal([@"c:\a\1.txt", @"c:\a\2.txt"], repository.DetailRequests);

        // 差し替えのたびに 1 件だけ確認する。
        Assert.Equal(2, inspector.Calls.Count);
    }

    [Fact]
    public async Task MovingTheSelection_DoesNotReopenOnItsOwn()
    {
        // 移動のたびに存在確認が走らないこと。開き直すのは Ctrl+→ を押したときだけ。
        var (viewModel, _, inspector) = Create();
        await viewModel.SearchAsync();

        await viewModel.OpenDetailAsync();
        viewModel.MoveSelection(1);

        Assert.Single(inspector.Calls);
        Assert.Equal(Target, viewModel.Detail!.Latest.TargetPath);
    }

    [Fact]
    public async Task Open_ReturnsFalseWhenTheRepositoryHasNoDetail()
    {
        var (viewModel, repository, inspector) = Create();
        repository.DetailToReturn = null;
        await viewModel.SearchAsync();

        Assert.False(await viewModel.OpenDetailAsync());
        Assert.False(viewModel.IsDetailOpen);
        Assert.Empty(inspector.Calls);
    }
}
