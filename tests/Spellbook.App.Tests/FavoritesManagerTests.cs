using Spellbook.App.ViewModels;
using Spellbook.Core.Domain;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>お気に入りの管理ウィンドウの状態。</summary>
public sealed class FavoritesManagerTests
{
    private static FavoritesManagerViewModel Create(FakeFavoriteRepository repository) => new(repository);

    private static FavoriteEntry Fav(string name, string path = @"C:\work\a.txt") =>
        FavoriteEntry.Create(name, path, TargetKind.File);

    private static async Task<(FavoritesManagerViewModel Vm, FakeFavoriteRepository Repo)> LoadedAsync(
        params string[] names)
    {
        var repository = new FakeFavoriteRepository();
        repository.Seed([.. names.Select(n => Fav(n))]);

        var viewModel = Create(repository);
        await viewModel.LoadAsync();

        return (viewModel, repository);
    }

    private static string[] Names(FavoritesManagerViewModel vm) =>
        [.. vm.Entries.Select(e => e.DisplayName)];

    // ---- 読み込み ----

    [Fact]
    public async Task Load_ShowsTheStoredOrder()
    {
        var (vm, _) = await LoadedAsync("A", "B", "C");

        Assert.Equal(["A", "B", "C"], Names(vm));
        Assert.False(vm.IsEmpty);
        Assert.Equal(0, vm.SelectedIndex);
    }

    [Fact]
    public async Task Load_WithNothingIsEmpty()
    {
        var (vm, _) = await LoadedAsync();

        Assert.True(vm.IsEmpty);
        Assert.Equal(-1, vm.SelectedIndex);
        Assert.Null(vm.Selected);
    }

    // ---- 追加 ----

    [Fact]
    public async Task Add_AppendsAndSelectsTheNewRow()
    {
        // 足した行を選んでおく。続けて並び替えたいことが多い。
        var (vm, _) = await LoadedAsync("A");

        Assert.True(await vm.AddAsync("B", @"C:\b.txt", TargetKind.File, ["経理"]));

        Assert.Equal(["A", "B"], Names(vm));
        Assert.Equal("B", vm.Selected?.DisplayName);
        Assert.Equal(["経理"], vm.Selected?.Tags);
    }

    [Fact]
    public async Task Add_RejectsEmptyInput()
    {
        // 表示名とパスはどちらも必須（要件）。
        var (vm, _) = await LoadedAsync();

        Assert.False(await vm.AddAsync("  ", @"C:\a.txt", TargetKind.File));
        Assert.False(await vm.AddAsync("A", "  ", TargetKind.File));
        Assert.Empty(vm.Entries);
    }

    [Fact]
    public async Task Add_DoesNotCheckTheTarget()
    {
        // **登録時に対象の存在を確かめない**（要件）。まだ無い場所も登録できる。
        var (vm, _) = await LoadedAsync();

        Assert.True(await vm.AddAsync("まだ無い", @"Z:\future\plan.xlsx", TargetKind.File));
        Assert.Single(vm.Entries);
    }

    // ---- 編集 ----

    [Fact]
    public async Task Update_KeepsThePosition()
    {
        // **編集で並びが動くと、直した覚えのない場所へ移る。**
        var (vm, _) = await LoadedAsync("A", "B", "C");
        vm.SelectedIndex = 1;

        Assert.True(await vm.UpdateSelectedAsync("B'", @"C:\b2.txt", TargetKind.Folder, ["会議"]));

        Assert.Equal(["A", "B'", "C"], Names(vm));
        Assert.Equal(1, vm.SelectedIndex);
        Assert.True(vm.Entries[1].IsFolder);
    }

    [Fact]
    public async Task Update_KeepsTheMissingRecord()
    {
        // 編集は「開こうとした」ことではない。記録を消してよい根拠が無い。
        var repository = new FakeFavoriteRepository();
        repository.Seed(Fav("消えた") with { IsMissing = true });

        var vm = Create(repository);
        await vm.LoadAsync();

        await vm.UpdateSelectedAsync("直した", @"C:\fixed.txt", TargetKind.File);

        Assert.True(vm.Entries[0].IsMissing);
    }

    [Fact]
    public async Task Update_WithoutASelectionDoesNothing()
    {
        var (vm, _) = await LoadedAsync();

        Assert.False(await vm.UpdateSelectedAsync("A", @"C:\a.txt", TargetKind.File));
    }

    // ---- 削除 ----

    [Fact]
    public async Task Remove_KeepsThePositionSelected()
    {
        var (vm, _) = await LoadedAsync("A", "B", "C");
        vm.SelectedIndex = 1;

        Assert.True(await vm.RemoveSelectedAsync());

        Assert.Equal(["A", "C"], Names(vm));
        Assert.Equal(1, vm.SelectedIndex);
    }

    [Fact]
    public async Task Remove_OfTheLastRowSelectsTheOneBefore()
    {
        var (vm, _) = await LoadedAsync("A", "B");
        vm.SelectedIndex = 1;

        await vm.RemoveSelectedAsync();

        Assert.Equal(["A"], Names(vm));
        Assert.Equal(0, vm.SelectedIndex);
    }

    [Fact]
    public async Task Remove_OfTheOnlyRowClearsTheSelection()
    {
        var (vm, _) = await LoadedAsync("A");

        await vm.RemoveSelectedAsync();

        Assert.Empty(vm.Entries);
        Assert.Equal(-1, vm.SelectedIndex);
        Assert.True(vm.IsEmpty);
    }

    // ---- 並び替え ----

    [Fact]
    public async Task Move_KeepsTheMovedRowSelected()
    {
        // **位置で選び直すと、動かすたびに別の行へ移る。**
        var (vm, _) = await LoadedAsync("A", "B", "C");
        vm.SelectedIndex = 2;

        Assert.True(await vm.MoveSelectedAsync(-1));

        Assert.Equal(["A", "C", "B"], Names(vm));
        Assert.Equal("C", vm.Selected?.DisplayName);
    }

    [Fact]
    public async Task Move_AtTheEdgeIsRefused()
    {
        var (vm, _) = await LoadedAsync("A", "B");

        vm.SelectedIndex = 0;
        Assert.False(vm.CanMoveUp);
        Assert.False(await vm.MoveSelectedAsync(-1));

        vm.SelectedIndex = 1;
        Assert.False(vm.CanMoveDown);
        Assert.False(await vm.MoveSelectedAsync(1));

        Assert.Equal(["A", "B"], Names(vm));
    }

    [Fact]
    public async Task Move_StatesFollowTheSelection()
    {
        // 端で押せないボタンを淡くするための値。
        var (vm, _) = await LoadedAsync("A", "B", "C");

        vm.SelectedIndex = 0;
        Assert.False(vm.CanMoveUp);
        Assert.True(vm.CanMoveDown);

        vm.SelectedIndex = 1;
        Assert.True(vm.CanMoveUp);
        Assert.True(vm.CanMoveDown);

        vm.SelectedIndex = 2;
        Assert.True(vm.CanMoveUp);
        Assert.False(vm.CanMoveDown);
    }

    // ---- 読み取り専用----

    [Fact]
    public async Task ReadOnly_RefusesEveryChange()
    {
        var (vm, _) = await LoadedAsync("A", "B");
        vm.IsReadOnly = true;

        Assert.False(vm.CanEdit);
        Assert.False(vm.CanModifySelection);
        Assert.False(vm.CanMoveUp);
        Assert.False(vm.CanMoveDown);

        Assert.False(await vm.AddAsync("C", @"C:\c.txt", TargetKind.File));
        Assert.False(await vm.UpdateSelectedAsync("A'", @"C:\a.txt", TargetKind.File));
        Assert.False(await vm.RemoveSelectedAsync());
        Assert.False(await vm.ReplaceAllAsync([Fav("X")]));

        Assert.Equal(["A", "B"], Names(vm));
    }

    // ---- 入れ替え（CSV の読み込み）----

    [Fact]
    public async Task ReplaceAll_SwapsTheWholeList()
    {
        // **追記ではない。**混ぜると同じ登録が二重に増える。
        var (vm, _) = await LoadedAsync("A", "B");

        Assert.True(await vm.ReplaceAllAsync([Fav("X"), Fav("Y")]));

        Assert.Equal(["X", "Y"], Names(vm));
    }
}
