using Spellbook.App.ViewModels;
using Spellbook.Core.Domain;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>非表示の指定の一覧ウィンドウ。</summary>
public sealed class HiddenRulesViewModelTests
{
    private static (HiddenRulesViewModel ViewModel, FakeHiddenRuleRepository Repository) Create()
    {
        var repository = new FakeHiddenRuleRepository();
        return (new HiddenRulesViewModel(repository), repository);
    }

    [Fact]
    public async Task Load_StartsEmpty()
    {
        var (viewModel, _) = Create();

        await viewModel.LoadAsync();

        Assert.True(viewModel.IsEmpty);
        Assert.Equal(0, viewModel.TotalCount);
    }

    /// <summary>直前に足した指定を取り消す場面が最も多い。</summary>
    [Fact]
    public async Task Load_OrdersByCreatedAtDescendingThenPathKey()
    {
        var (viewModel, repository) = Create();

        repository.Now = new DateTimeOffset(2026, 8, 18, 9, 0, 0, TimeSpan.FromHours(9));
        await repository.AddAsync(@"C:\b", HiddenScope.Subtree);

        repository.Now = new DateTimeOffset(2026, 8, 19, 9, 0, 0, TimeSpan.FromHours(9));
        await repository.AddAsync(@"C:\z", HiddenScope.Subtree);
        await repository.AddAsync(@"C:\a", HiddenScope.Subtree);

        await viewModel.LoadAsync();

        Assert.Equal([@"C:\a", @"C:\z", @"C:\b"], viewModel.Rules.Select(r => r.Path));
    }

    [Fact]
    public async Task Filter_NarrowsTheListButKeepsTheTotal()
    {
        var (viewModel, repository) = Create();
        await repository.AddAsync(@"C:\Temp\Downloads", HiddenScope.Subtree);
        await repository.AddAsync(@"C:\Work\Reports", HiddenScope.Subtree);

        viewModel.PathFilter = "downloads";
        await viewModel.LoadAsync();

        Assert.Equal(@"C:\Temp\Downloads", Assert.Single(viewModel.Rules).Path);

        // 件数表示は全体を出す（絞り込みで消えたことが分かるように）。
        Assert.Equal(2, viewModel.TotalCount);
    }

    /// <summary>Recent に現れる前のフォルダを先回りして指定できる唯一の経路。</summary>
    [Fact]
    public async Task AddFolder_StoresASubtreeRuleAndReloads()
    {
        var (viewModel, repository) = Create();

        Assert.True(await viewModel.AddFolderAsync(@"D:\まだ使っていない置き場"));

        var (path, scope) = Assert.Single(repository.Added);
        Assert.Equal(@"D:\まだ使っていない置き場", path);
        Assert.Equal(HiddenScope.Subtree, scope);

        // 一覧へ即座に出る。レコードが 1 件も無くてもここには現れる。
        Assert.Single(viewModel.Rules);
        Assert.Equal(1, viewModel.TotalCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AddFolder_IgnoresBlankPaths(string path)
    {
        var (viewModel, repository) = Create();

        Assert.False(await viewModel.AddFolderAsync(path));
        Assert.Empty(repository.Added);
    }

    [Fact]
    public async Task Remove_DropsTheRuleAndReloads()
    {
        var (viewModel, repository) = Create();
        var rule = await repository.AddAsync(@"C:\temp", HiddenScope.Subtree);
        await viewModel.LoadAsync();

        Assert.True(await viewModel.RemoveAsync(rule));

        Assert.Equal(rule.Id, Assert.Single(repository.Removed));
        Assert.True(viewModel.IsEmpty);
        Assert.Equal(0, viewModel.TotalCount);
    }

    /// <summary>読み取り専用では書き込みを一切行わない。</summary>
    [Fact]
    public async Task ReadOnly_RejectsEveryWrite()
    {
        var (viewModel, repository) = Create();
        var rule = await repository.AddAsync(@"C:\temp", HiddenScope.Subtree);
        repository.Added.Clear();

        viewModel.IsReadOnly = true;
        await viewModel.LoadAsync();

        Assert.False(viewModel.CanEdit);
        Assert.False(await viewModel.AddFolderAsync(@"C:\other"));
        Assert.False(await viewModel.RemoveAsync(rule));

        Assert.Empty(repository.Added);
        Assert.Empty(repository.Removed);

        // 読むほうは通る。何が隠れているかは確認できる必要がある。
        Assert.Single(viewModel.Rules);
    }

    [Fact]
    public async Task AddFolder_ReportsFailure()
    {
        var (viewModel, repository) = Create();
        repository.ThrowOnAdd = new InvalidOperationException("書けません");

        Assert.False(await viewModel.AddFolderAsync(@"C:\temp"));

        Assert.Equal(Messages.HiddenRuleAddFailure, viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Remove_ReportsFailure()
    {
        var (viewModel, repository) = Create();
        var rule = await repository.AddAsync(@"C:\temp", HiddenScope.Subtree);
        await viewModel.LoadAsync();
        repository.ThrowOnRemove = new InvalidOperationException("書けません");

        Assert.False(await viewModel.RemoveAsync(rule));

        Assert.Equal(Messages.HiddenRuleRemoveFailure, viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
    }
}
