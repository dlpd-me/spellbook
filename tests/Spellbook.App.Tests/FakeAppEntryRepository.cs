using Spellbook.Core.Domain;
using Spellbook.Core.Repositories;
using Spellbook.Core.Text;

namespace Spellbook.App.Tests;

/// <summary>
/// アプリ一覧のメモリ実装。突き合わせの規則は SQL 側と同じ形にそろえる。
/// </summary>
/// <remarks>
/// SQL の挙動は <c>Spellbook.Data.Tests</c> が確かめる。ここで見たいのは ViewModel の
/// 状態遷移だけ。
/// </remarks>
internal sealed class FakeAppEntryRepository : IAppEntryRepository
{
    private readonly List<AppEntry> _entries = [];
    private long _nextId = 1;

    public List<string?> Filters { get; } = [];

    public List<long> ResetCalls { get; } = [];

    public Exception? ThrowOnSearch { get; set; }

    /// <summary>走査が一度も完了していない状態を作るためのフラグ。</summary>
    public bool HasSynced { get; private set; }

    public void Seed(params AppEntry[] entries)
    {
        foreach (var entry in entries)
        {
            _entries.Add(entry with { Id = _nextId++ });
        }

        HasSynced = true;
    }

    public Task<IReadOnlyList<AppEntry>> SearchAsync(
        string? filter = null, int limit = 100, CancellationToken cancellationToken = default)
    {
        Filters.Add(filter);

        if (ThrowOnSearch is not null)
        {
            throw ThrowOnSearch;
        }

        var normalized = TextNormalizer.Normalize(filter);

        IReadOnlyList<AppEntry> result =
        [
            .. _entries
                .Where(e => normalized.Length == 0
                    || e.DisplayNameKey.Contains(normalized, StringComparison.Ordinal))
                .OrderByDescending(e => e.LaunchCount)
                .ThenBy(e => e.DisplayNameKey, StringComparer.Ordinal)
                .Take(limit),
        ];

        return Task.FromResult(result);
    }

    public Task<long> CountAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult((long)_entries.Count);

    public Task<DateTimeOffset?> GetLastSyncedAtAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<DateTimeOffset?>(
            HasSynced && _entries.Count > 0 ? _entries.Max(e => e.LastSyncedAt) : null);

    public Task<AppSyncResult> ReplaceAllAsync(
        IReadOnlyList<AppEntry> entries, CancellationToken cancellationToken = default)
    {
        var added = 0;
        var updated = 0;

        var keys = new HashSet<string>(_entries.Select(e => e.ParsingKey), StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            var index = _entries.FindIndex(e => e.ParsingKey == entry.ParsingKey);
            if (index >= 0)
            {
                // 起動回数は触らない。
                _entries[index] = entry with { Id = _entries[index].Id, LaunchCount = _entries[index].LaunchCount };
                updated++;
                keys.Remove(entry.ParsingKey);
            }
            else
            {
                _entries.Add(entry with { Id = _nextId++ });
                added++;
            }
        }

        var removed = _entries.RemoveAll(e => keys.Contains(e.ParsingKey));

        HasSynced = true;
        return Task.FromResult(new AppSyncResult(added, updated, removed));
    }

    public Task<bool> IncrementLaunchCountAsync(
        string parsingKey, CancellationToken cancellationToken = default)
    {
        var index = _entries.FindIndex(e => e.ParsingKey == parsingKey);
        if (index < 0)
        {
            return Task.FromResult(false);
        }

        _entries[index] = _entries[index] with { LaunchCount = _entries[index].LaunchCount + 1 };
        return Task.FromResult(true);
    }

    public Task<int> ResetLaunchCountsAsync(CancellationToken cancellationToken = default)
    {
        var count = 0;
        for (var i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].LaunchCount != 0)
            {
                _entries[i] = _entries[i] with { LaunchCount = 0 };
                count++;
            }
        }

        ResetCalls.Add(count);
        return Task.FromResult(count);
    }

    /// <summary>テストから起動回数を読む。</summary>
    public int LaunchCountOf(string parsingKey) =>
        _entries.FirstOrDefault(e => e.ParsingKey == parsingKey)?.LaunchCount ?? -1;
}
