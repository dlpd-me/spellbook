using Spellbook.Core.Domain;
using Spellbook.Core.Repositories;

namespace Spellbook.App.Tests;

/// <summary>
/// メモリ上のお気に入り。**ファイルシステムにも DB にも触れない。**
/// </summary>
internal sealed class FakeFavoriteRepository : IFavoriteRepository
{
    private readonly List<FavoriteEntry> _entries = [];

    private long _nextId = 1;

    /// <summary><c>SetMissingAsync</c> の呼び出し回数。**開く操作の外で呼んでいないか**の検証に使う。</summary>
    public int MissingUpdates { get; private set; }

    /// <summary><c>ListAsync</c> の呼び出し回数。絞り込みのたびに問い合わせていないかの検証に使う。</summary>
    public int Reads { get; private set; }

    public void Seed(params FavoriteEntry[] entries)
    {
        foreach (var entry in entries)
        {
            _entries.Add(entry with { Id = _nextId, SortOrder = (int)_nextId - 1 });
            _nextId++;
        }
    }

    public Task<IReadOnlyList<FavoriteEntry>> ListAsync(CancellationToken cancellationToken = default)
    {
        Reads++;
        return Task.FromResult<IReadOnlyList<FavoriteEntry>>([.. _entries.OrderBy(e => e.SortOrder)]);
    }

    public Task<long> CountAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult((long)_entries.Count);

    public Task<FavoriteEntry> AddAsync(FavoriteEntry entry, CancellationToken cancellationToken = default)
    {
        var stored = entry with { Id = _nextId++, SortOrder = _entries.Count };
        _entries.Add(stored);
        return Task.FromResult(stored);
    }

    public Task<bool> UpdateAsync(FavoriteEntry entry, CancellationToken cancellationToken = default)
    {
        var index = _entries.FindIndex(e => e.Id == entry.Id);
        if (index < 0)
        {
            return Task.FromResult(false);
        }

        _entries[index] = entry with { SortOrder = _entries[index].SortOrder };
        return Task.FromResult(true);
    }

    public Task<bool> RemoveAsync(long id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_entries.RemoveAll(e => e.Id == id) > 0);

    public Task<bool> MoveAsync(long id, int delta, CancellationToken cancellationToken = default)
    {
        var ordered = _entries.OrderBy(e => e.SortOrder).ToList();
        var index = ordered.FindIndex(e => e.Id == id);
        var target = index + (delta < 0 ? -1 : 1);

        if (index < 0 || target < 0 || target >= ordered.Count)
        {
            return Task.FromResult(false);
        }

        (ordered[index], ordered[target]) = (ordered[target], ordered[index]);

        for (var i = 0; i < ordered.Count; i++)
        {
            var position = _entries.FindIndex(e => e.Id == ordered[i].Id);
            _entries[position] = ordered[i] with { SortOrder = i };
        }

        return Task.FromResult(true);
    }

    public Task SetMissingAsync(long id, bool isMissing, CancellationToken cancellationToken = default)
    {
        MissingUpdates++;

        var index = _entries.FindIndex(e => e.Id == id);
        if (index >= 0)
        {
            _entries[index] = _entries[index] with { IsMissing = isMissing };
        }

        return Task.CompletedTask;
    }

    public Task ReplaceAllAsync(
        IReadOnlyList<FavoriteEntry> entries,
        CancellationToken cancellationToken = default)
    {
        _entries.Clear();
        _nextId = 1;
        Seed([.. entries]);
        return Task.CompletedTask;
    }
}
