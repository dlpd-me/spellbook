using Spellbook.Core.Domain;
using Spellbook.Core.Repositories;
using Spellbook.Core.Search;

namespace Spellbook.App.Tests;

/// <summary>ViewModel の状態遷移を確かめるためのメモリ実装。</summary>
/// <param name="timeProvider">
/// <see cref="SearchDelay"/> の待ちに使う時計。手で進める時計を渡すと、検索が返る順序を
/// 実時間に頼らず決められる。
/// </param>
internal sealed class FakeRepository(TimeProvider? timeProvider = null) : IRecentEntryRepository
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly List<SearchResultItem> _items = [];

    public List<SearchQuery> Queries { get; } = [];

    public List<(string PathKey, LinkState State)> LinkStateUpdates { get; } = [];

    public Exception? ThrowOnSearch { get; set; }

    /// <summary>検索が返るまでの待ち。取り消しの検証に使う。</summary>
    public TimeSpan SearchDelay { get; set; } = TimeSpan.Zero;

    public void Seed(params string[] targetPaths)
    {
        _items.Clear();
        var baseTime = new DateTimeOffset(2026, 8, 9, 12, 0, 0, TimeSpan.FromHours(9));

        for (var i = 0; i < targetPaths.Length; i++)
        {
            _items.Add(new SearchResultItem
            {
                TargetPathKey = targetPaths[i].ToLowerInvariant(),
                TargetPath = targetPaths[i],
                DisplayName = Core.Text.TextNormalizer.GetDisplayName(targetPaths[i]),
                TargetKind = TargetKind.File,
                Extension = Core.Text.TextNormalizer.GetExtension(targetPaths[i]),
                LastUsedAt = baseTime.AddMinutes(-i),
                SourceCount = 1,
            });
        }
    }

    /// <summary>フォルダの結果を入れる。フォルダパネルの起点の判定に使う。</summary>
    public void SeedFolders(params string[] targetPaths)
    {
        _items.Clear();
        var baseTime = new DateTimeOffset(2026, 8, 9, 12, 0, 0, TimeSpan.FromHours(9));

        for (var i = 0; i < targetPaths.Length; i++)
        {
            _items.Add(new SearchResultItem
            {
                TargetPathKey = targetPaths[i].ToLowerInvariant(),
                TargetPath = targetPaths[i],
                DisplayName = Core.Text.TextNormalizer.GetDisplayName(targetPaths[i]),
                TargetKind = TargetKind.Folder,
                Extension = string.Empty,
                LastUsedAt = baseTime.AddMinutes(-i),
                SourceCount = 1,
            });
        }
    }

    public async Task<IReadOnlyList<SearchResultItem>> SearchAsync(

        SearchQuery query, SearchCursor? cursor, int limit, CancellationToken cancellationToken = default)
    {
        Queries.Add(query);

        if (SearchDelay > TimeSpan.Zero)
        {
            await Task.Delay(SearchDelay, _timeProvider, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (ThrowOnSearch is not null)
        {
            throw ThrowOnSearch;
        }

        var source = _items.AsEnumerable();

        if (cursor is not null)
        {
            source = source.Where(i =>
                i.LastUsedAt < cursor.LastUsedAt
                || (i.LastUsedAt == cursor.LastUsedAt
                    && string.CompareOrdinal(i.TargetPathKey, cursor.TargetPathKey) > 0));
        }

        if (query.Terms.Count > 0)
        {
            // 本物は LIKE。ここでは前後の % を外した素の語での部分一致で足りる。
            // 除外語は否定して当てる。
            source = source.Where(i => query.Terms.All(t =>
            {
                var text = t.Pattern.Trim('%');
                var hit = i.TargetPathKey.Contains(text, StringComparison.Ordinal)
                    || Core.Text.TextNormalizer.Normalize(i.DisplayName)
                        .Contains(text, StringComparison.Ordinal);

                return t.IsExcluded ? !hit : hit;
            }));
        }

        if (query.Kind == TargetKindFilter.FolderOnly)
        {
            source = source.Where(i => i.TargetKind == TargetKind.Folder);
        }

        return [.. source.Take(limit)];
    }

    public Task UpdateLinkStateAsync(
        string targetPathKey, LinkState state, CancellationToken cancellationToken = default)
    {
        LinkStateUpdates.Add((targetPathKey, state));
        return Task.CompletedTask;
    }

    public Task<int> UpsertAsync(IReadOnlyList<RecentEntry> entries, CancellationToken cancellationToken = default) =>
        Task.FromResult(0);

    public Task<RecentEntry?> FindAsync(
        int shortcutCreatedDate, string targetPathKey, CancellationToken cancellationToken = default) =>
        Task.FromResult<RecentEntry?>(null);

    /// <summary>詳細パネル用。<see cref="DetailToReturn"/> をそのまま返す。</summary>
    public TargetDetail? DetailToReturn { get; set; }

    public List<string> DetailRequests { get; } = [];

    public Task<TargetDetail?> GetDetailAsync(string targetPathKey, CancellationToken cancellationToken = default)
    {
        DetailRequests.Add(targetPathKey);
        return Task.FromResult(DetailToReturn);
    }
    public Task<long> CountAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult((long)_items.Count);

    public async IAsyncEnumerable<RecentEntry> EnumerateAllAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield break;
    }
}
