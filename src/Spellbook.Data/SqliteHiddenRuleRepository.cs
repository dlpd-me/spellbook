using Microsoft.Data.Sqlite;
using Spellbook.Core.Domain;
using Spellbook.Core.Repositories;
using Spellbook.Core.Text;
using Spellbook.Core.Time;

namespace Spellbook.Data;

/// <summary>
/// <see cref="IHiddenRuleRepository"/> の SQLite 実装。
/// </summary>
/// <remarks>
/// <para>
/// 追加・解除は <c>hidden_rules</c> の書き換えと <c>recent_entries.target_visible</c> の
/// 塗り直しを**同じトランザクション**で行う。分けると、指定はあるのに隠れていない行が残る。
/// </para>
/// <para>
/// 塗り直しは対象を絞る。追加なら新しい指定に該当する行だけ、解除なら解除した指定に
/// 該当していた行だけを見る。10 万行を毎回書き直すと待ちが出る。
/// </para>
/// </remarks>
public sealed class SqliteHiddenRuleRepository : IHiddenRuleRepository
{
    /// <summary>
    /// 1 つの指定が対象行に当たるかの条件。
    /// </summary>
    /// <remarks>
    /// <c>LIKE</c> を使わない。パスに含まれる <c>_</c> や <c>%</c> がメタ文字として
    /// 効いてしまうため、区切りを足した接頭辞との等値比較で判定する。
    /// 判定の規則は <see cref="HiddenRuleMatcher"/> と一致させること。
    /// </remarks>
    private const string MatchesRulePredicate =
        """
        (   $rulePathKey = recent_entries.target_path_key
         OR ($ruleScope = 1
             AND substr(recent_entries.target_path_key, 1, length($rulePathPrefix)) = $rulePathPrefix))
        """;

    /// <summary>いずれかの指定に当たるか。解除のときに「他の指定」を見るために使う。</summary>
    private const string MatchesAnyRulePredicate =
        """
        EXISTS (
            SELECT 1 FROM hidden_rules AS r
            WHERE r.path_key = recent_entries.target_path_key
               OR (r.scope = 1
                   AND substr(recent_entries.target_path_key, 1, length(r.path_prefix)) = r.path_prefix))
        """;

    private const string SelectColumns = "id, path_key, path, path_prefix, scope, created_at";

    private readonly SqliteConnectionFactory _factory;
    private readonly WriteQueue _writeQueue;
    private readonly TimeProvider _timeProvider;

    public SqliteHiddenRuleRepository(
        SqliteConnectionFactory factory,
        WriteQueue writeQueue,
        TimeProvider? timeProvider = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _writeQueue = writeQueue ?? throw new ArgumentNullException(nameof(writeQueue));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<IReadOnlyList<HiddenRule>> ListAsync(
        string? pathFilter = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<HiddenRule>>(
            () =>
            {
                using var connection = _factory.CreateAndOpen();
                using var command = connection.CreateCommand();

                var normalizedFilter = TextNormalizer.Normalize(pathFilter);

                // 並びは指定した日の降順、同日は path_key の昇順で安定させる。
                command.CommandText = normalizedFilter.Length == 0
                    ? $"""
                       SELECT {SelectColumns} FROM hidden_rules
                       ORDER BY created_at DESC, path_key ASC;
                       """
                    : $"""
                       SELECT {SelectColumns} FROM hidden_rules
                       WHERE  path_key LIKE $filter ESCAPE '\'
                       ORDER BY created_at DESC, path_key ASC;
                       """;

                if (normalizedFilter.Length > 0)
                {
                    // 絞り込みは利用者が打った語。ここは LIKE で構わないが、
                    // 打った `_` や `%` を文字として扱うためエスケープする。
                    command.Parameters.AddWithValue(
                        "$filter", TextNormalizer.ToContainsPattern(normalizedFilter));
                }

                var rules = new List<HiddenRule>();
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    rules.Add(Read(reader));
                }

                return rules;
            },
            cancellationToken);
    }

    public Task<long> CountAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(
            () =>
            {
                using var connection = _factory.CreateAndOpen();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM hidden_rules;";
                return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            },
            cancellationToken);
    }

    public Task<HiddenRule> AddAsync(
        string path,
        HiddenScope scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var rule = HiddenRule.Create(path, scope, _timeProvider.GetLocalNow());

        return _writeQueue.EnqueueAsync(
            (connection, _) =>
            {
                using var transaction = connection.BeginTransaction();

                // 冪等。同じ (path_key, scope) が既にあれば増やさない。
                // path と created_at は最初の指定のものを残す（いつ足したかが変わると並びが動く）。
                using (var insert = connection.CreateCommand())
                {
                    insert.Transaction = transaction;
                    insert.CommandText =
                        """
                        INSERT INTO hidden_rules (path_key, path, path_prefix, scope, created_at)
                        VALUES ($pathKey, $path, $pathPrefix, $scope, $createdAt)
                        ON CONFLICT (path_key, scope) DO NOTHING;
                        """;
                    insert.Parameters.AddWithValue("$pathKey", rule.PathKey);
                    insert.Parameters.AddWithValue("$path", rule.Path);
                    insert.Parameters.AddWithValue("$pathPrefix", rule.PathPrefix);
                    insert.Parameters.AddWithValue("$scope", (int)rule.Scope);
                    insert.Parameters.AddWithValue("$createdAt", Timestamps.Format(rule.CreatedAt));
                    insert.ExecuteNonQuery();
                }

                var stored = FindByIdentity(connection, transaction, rule.PathKey, rule.Scope)
                    ?? throw new RepositoryException("非表示の指定を保存できませんでした。");

                // 該当する行だけを塗る。全行を書き直さない。
                using (var repaint = connection.CreateCommand())
                {
                    repaint.Transaction = transaction;
                    repaint.CommandText =
                        $"""
                         UPDATE recent_entries
                         SET    target_visible = 0
                         WHERE  target_visible = 1
                           AND  {MatchesRulePredicate};
                         """;
                    AddRuleParameters(repaint, stored);
                    repaint.ExecuteNonQuery();
                }

                transaction.Commit();
                return stored;
            },
            cancellationToken);
    }

    public Task<bool> RemoveAsync(long id, CancellationToken cancellationToken = default)
    {
        return _writeQueue.EnqueueAsync(
            (connection, _) =>
            {
                using var transaction = connection.BeginTransaction();

                var existing = FindById(connection, transaction, id);
                if (existing is null)
                {
                    transaction.Rollback();
                    return false;
                }

                using (var delete = connection.CreateCommand())
                {
                    delete.Transaction = transaction;
                    delete.CommandText = "DELETE FROM hidden_rules WHERE id = $id;";
                    delete.Parameters.AddWithValue("$id", id);
                    delete.ExecuteNonQuery();
                }

                // 消した指定に当たっていた行のうち、**他のどの指定にも当たらないもの**だけを戻す。
                // ファイル指定とフォルダ配下指定は重なり得るため、無条件に戻すと片方が効かなくなる。
                using (var repaint = connection.CreateCommand())
                {
                    repaint.Transaction = transaction;
                    repaint.CommandText =
                        $"""
                         UPDATE recent_entries
                         SET    target_visible = 1
                         WHERE  target_visible = 0
                           AND  {MatchesRulePredicate}
                           AND  NOT {MatchesAnyRulePredicate};
                         """;
                    AddRuleParameters(repaint, existing);
                    repaint.ExecuteNonQuery();
                }

                transaction.Commit();
                return true;
            },
            cancellationToken);
    }

    public Task<IReadOnlyList<HiddenRule>> FindMatchingAsync(
        string targetPathKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetPathKey);

        return Task.Run<IReadOnlyList<HiddenRule>>(
            () =>
            {
                using var connection = _factory.CreateAndOpen();
                using var command = connection.CreateCommand();
                command.CommandText =
                    $"""
                     SELECT {SelectColumns} FROM hidden_rules
                     WHERE  path_key = $targetPathKey
                        OR  (scope = 1 AND substr($targetPathKey, 1, length(path_prefix)) = path_prefix);
                     """;
                command.Parameters.AddWithValue("$targetPathKey", targetPathKey);

                var rules = new List<HiddenRule>();
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    rules.Add(Read(reader));
                }

                return rules;
            },
            cancellationToken);
    }

    private static void AddRuleParameters(SqliteCommand command, HiddenRule rule)
    {
        command.Parameters.AddWithValue("$rulePathKey", rule.PathKey);
        command.Parameters.AddWithValue("$rulePathPrefix", rule.PathPrefix);
        command.Parameters.AddWithValue("$ruleScope", (int)rule.Scope);
    }

    private static HiddenRule? FindByIdentity(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string pathKey,
        HiddenScope scope)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"SELECT {SelectColumns} FROM hidden_rules WHERE path_key = $pathKey AND scope = $scope;";
        command.Parameters.AddWithValue("$pathKey", pathKey);
        command.Parameters.AddWithValue("$scope", (int)scope);

        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    private static HiddenRule? FindById(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT {SelectColumns} FROM hidden_rules WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);

        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    private static HiddenRule Read(SqliteDataReader reader) =>
        new()
        {
            Id = reader.GetInt64(0),
            PathKey = reader.GetString(1),
            Path = reader.GetString(2),
            PathPrefix = reader.GetString(3),
            Scope = (HiddenScope)reader.GetInt32(4),
            CreatedAt = Timestamps.Parse(reader.GetString(5)),
        };
}
