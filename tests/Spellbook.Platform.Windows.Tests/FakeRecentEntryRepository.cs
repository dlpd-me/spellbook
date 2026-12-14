using Spellbook.Core.Domain;
using Spellbook.Core.Repositories;
using Spellbook.Core.Search;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>
/// 同期の統括を確かめるためのメモリ実装。SQLite の挙動は Data のテストで見ている。
/// </summary>
internal sealed class FakeRecentEntryRepository : IRecentEntryRepository
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(int Date, string PathKey), RecentEntry> _entries = [];

    public List<int> UpsertBatchSizes { get; } = [];

    public int UpsertCallCount { get; private set; }

    public IReadOnlyCollection<RecentEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Values];
            }
        }
    }

    public Task<int> UpsertAsync(IReadOnlyList<RecentEntry> entries, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            UpsertCallCount++;
            UpsertBatchSizes.Add(entries.Count);

            foreach (var entry in entries)
            {
                _entries[(entry.ShortcutCreatedDate, entry.TargetPathKey)] = entry;
            }

            return Task.FromResult(entries.Count);
        }
    }

    public Task<RecentEntry?> FindAsync(
        int shortcutCreatedDate, string targetPathKey, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(
                _entries.TryGetValue((shortcutCreatedDate, targetPathKey), out var entry) ? entry : null);
        }
    }

    /// <summary>詳細パネルはこのテストの対象外。呼ばれない前提で null を返す。</summary>
    public Task<TargetDetail?> GetDetailAsync(string targetPathKey, CancellationToken cancellationToken = default) =>
        Task.FromResult<TargetDetail?>(null);
    public Task<long> CountAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult((long)_entries.Count);
        }
    }

    public Task<IReadOnlyList<SearchResultItem>> SearchAsync(
        SearchQuery query, SearchCursor? cursor, int limit, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("同期のテストでは使わない。");

    public async IAsyncEnumerable<RecentEntry> EnumerateAllAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var entry in Entries)
        {
            yield return entry;
        }

        await Task.CompletedTask;
    }

    public Task UpdateLinkStateAsync(
        string targetPathKey, LinkState state, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            foreach (var key in _entries.Keys.Where(k => k.PathKey == targetPathKey).ToArray())
            {
                _entries[key] = _entries[key] with { LinkState = state };
            }

            return Task.CompletedTask;
        }
    }
}
