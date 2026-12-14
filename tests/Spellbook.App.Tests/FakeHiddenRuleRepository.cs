using Spellbook.Core.Domain;
using Spellbook.Core.Repositories;
using Spellbook.Core.Text;

namespace Spellbook.App.Tests;

/// <summary>
/// 非表示の指定のメモリ実装。塗り直しは <see cref="HiddenRuleMatcher"/> と同じ規則で行う。
/// </summary>
/// <remarks>
/// SQL 側の挙動は <c>Spellbook.Data.Tests</c> が確かめる。ここで見たいのは ViewModel の
/// 状態遷移だけなので、突き合わせは Core の実装をそのまま使う。
/// </remarks>
internal sealed class FakeHiddenRuleRepository : IHiddenRuleRepository
{
    private readonly List<HiddenRule> _rules = [];
    private long _nextId = 1;

    public DateTimeOffset Now { get; set; } = new(2026, 8, 19, 10, 0, 0, TimeSpan.FromHours(9));

    public List<(string Path, HiddenScope Scope)> Added { get; } = [];

    public List<long> Removed { get; } = [];

    public Exception? ThrowOnAdd { get; set; }

    public Exception? ThrowOnRemove { get; set; }

    public IReadOnlyList<HiddenRule> Rules => _rules;

    public Task<IReadOnlyList<HiddenRule>> ListAsync(
        string? pathFilter = null, CancellationToken cancellationToken = default)
    {
        var filter = TextNormalizer.Normalize(pathFilter);

        IReadOnlyList<HiddenRule> result =
        [
            .. _rules
                .Where(r => filter.Length == 0 || r.PathKey.Contains(filter, StringComparison.Ordinal))
                .OrderByDescending(r => r.CreatedAt)
                .ThenBy(r => r.PathKey, StringComparer.Ordinal),
        ];

        return Task.FromResult(result);
    }

    public Task<long> CountAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult((long)_rules.Count);

    public Task<HiddenRule> AddAsync(
        string path, HiddenScope scope, CancellationToken cancellationToken = default)
    {
        if (ThrowOnAdd is not null)
        {
            throw ThrowOnAdd;
        }

        Added.Add((path, scope));

        var created = HiddenRule.Create(path, scope, Now);

        // 冪等。同じ (path_key, scope) は増やさない。
        if (_rules.FirstOrDefault(r => r.PathKey == created.PathKey && r.Scope == scope) is { } existing)
        {
            return Task.FromResult(existing);
        }

        var stored = created with { Id = _nextId++ };
        _rules.Add(stored);
        return Task.FromResult(stored);
    }

    public Task<bool> RemoveAsync(long id, CancellationToken cancellationToken = default)
    {
        if (ThrowOnRemove is not null)
        {
            throw ThrowOnRemove;
        }

        Removed.Add(id);
        return Task.FromResult(_rules.RemoveAll(r => r.Id == id) > 0);
    }

    public Task<IReadOnlyList<HiddenRule>> FindMatchingAsync(
        string targetPathKey, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<HiddenRule> result =
            [.. _rules.Where(r => HiddenRuleMatcher.Matches(r, targetPathKey))];

        return Task.FromResult(result);
    }
}
