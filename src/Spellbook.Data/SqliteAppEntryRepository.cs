using System.Globalization;
using Microsoft.Data.Sqlite;
using Spellbook.Core.Domain;
using Spellbook.Core.Repositories;
using Spellbook.Core.Text;
using Spellbook.Core.Time;

namespace Spellbook.Data;

/// <summary>
/// <see cref="IAppEntryRepository"/> の SQLite 実装。
/// </summary>
public sealed class SqliteAppEntryRepository : IAppEntryRepository
{
    private const string SelectColumns =
        """
        id, parsing_key, parsing_name, display_name, display_name_key,
        target_path, icon_source_path, icon_index, launch_count, last_synced_at,
        exe_name_key
        """;

    /// <summary>
    /// 走査で使う upsert。
    /// </summary>
    /// <remarks>
    /// **<c>launch_count</c> を <c>DO UPDATE SET</c> に並べない**。
    /// 並べると走査のたびに 0 へ戻り、並び順が起動のたびに壊れる。
    /// </remarks>
    private const string UpsertSql =
        """
        INSERT INTO app_entries (
            parsing_key, parsing_name, display_name, display_name_key,
            target_path, icon_source_path, icon_index, launch_count, last_synced_at,
            exe_name_key)
        VALUES ($parsingKey, $parsingName, $displayName, $displayNameKey,
                $targetPath, $iconSourcePath, $iconIndex, 0, $lastSyncedAt,
                $exeNameKey)
        ON CONFLICT (parsing_key) DO UPDATE SET
            -- launch_count はここに並べない。走査で回数を失わせない。
            parsing_name     = excluded.parsing_name,
            display_name     = excluded.display_name,
            display_name_key = excluded.display_name_key,
            target_path      = excluded.target_path,
            icon_source_path = excluded.icon_source_path,
            icon_index       = excluded.icon_index,
            last_synced_at   = excluded.last_synced_at,
            exe_name_key     = excluded.exe_name_key;
        """;

    private readonly SqliteConnectionFactory _factory;
    private readonly WriteQueue _writeQueue;

    public SqliteAppEntryRepository(SqliteConnectionFactory factory, WriteQueue writeQueue)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _writeQueue = writeQueue ?? throw new ArgumentNullException(nameof(writeQueue));
    }

    public Task<IReadOnlyList<AppEntry>> SearchAsync(
        string? filter = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        return Task.Run<IReadOnlyList<AppEntry>>(
            () =>
            {
                using var connection = _factory.CreateAndOpen();
                using var command = connection.CreateCommand();

                var normalized = TextNormalizer.Normalize(filter);

                // 並びは launch_count の降順、同数は表示名の昇順（要件）。
                // 未起動（0）は自然に最後へ来る。
                command.CommandText = normalized.Length == 0
                    ? $"""
                       SELECT {SelectColumns} FROM app_entries
                       ORDER BY launch_count DESC, display_name_key ASC
                       LIMIT $limit;
                       """
                    : $"""
                       SELECT {SelectColumns} FROM app_entries
                       WHERE  display_name_key LIKE $filter ESCAPE '\'
                          OR  (exe_name_key <> '' AND exe_name_key LIKE $filter ESCAPE '\')
                       ORDER BY launch_count DESC, display_name_key ASC
                       LIMIT $limit;
                       """;

                if (normalized.Length > 0)
                {
                    // ToContainsPattern を使う。ToSearchPattern ではない。
                    // ワイルドカードと除外は解釈しない。`*` `?` は文字のまま当てる。
                    command.Parameters.AddWithValue("$filter", TextNormalizer.ToContainsPattern(normalized));
                }

                command.Parameters.AddWithValue("$limit", limit);

                var entries = new List<AppEntry>();
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    entries.Add(Read(reader));
                }

                return entries;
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
                command.CommandText = "SELECT COUNT(*) FROM app_entries;";
                return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            },
            cancellationToken);
    }

    public Task<DateTimeOffset?> GetLastSyncedAtAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<DateTimeOffset?>(
            () =>
            {
                using var connection = _factory.CreateAndOpen();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT MAX(last_synced_at) FROM app_entries;";

                return command.ExecuteScalar() is string text && text.Length > 0
                    ? Timestamps.Parse(text)
                    : null;
            },
            cancellationToken);
    }

    public Task<AppSyncResult> ReplaceAllAsync(
        IReadOnlyList<AppEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        return _writeQueue.EnqueueAsync(
            (connection, _) =>
            {
                using var transaction = connection.BeginTransaction();

                // 突き合わせの前に、いまある解析名を控える。
                // 追加と更新を数え分けるためで、削除の判定にも使う。
                var existing = ReadAllKeys(connection, transaction);

                var added = 0;
                var updated = 0;

                using (var upsert = connection.CreateCommand())
                {
                    upsert.Transaction = transaction;
                    upsert.CommandText = UpsertSql;

                    var parsingKey = upsert.Parameters.Add("$parsingKey", SqliteType.Text);
                    var parsingName = upsert.Parameters.Add("$parsingName", SqliteType.Text);
                    var displayName = upsert.Parameters.Add("$displayName", SqliteType.Text);
                    var displayNameKey = upsert.Parameters.Add("$displayNameKey", SqliteType.Text);
                    var targetPath = upsert.Parameters.Add("$targetPath", SqliteType.Text);
                    var iconSourcePath = upsert.Parameters.Add("$iconSourcePath", SqliteType.Text);
                    var iconIndex = upsert.Parameters.Add("$iconIndex", SqliteType.Integer);
                    var lastSyncedAt = upsert.Parameters.Add("$lastSyncedAt", SqliteType.Text);
                    var exeNameKey = upsert.Parameters.Add("$exeNameKey", SqliteType.Text);

                    foreach (var entry in entries)
                    {
                        parsingKey.Value = entry.ParsingKey;
                        parsingName.Value = entry.ParsingName;
                        displayName.Value = entry.DisplayName;
                        displayNameKey.Value = entry.DisplayNameKey;
                        targetPath.Value = entry.TargetPath;
                        iconSourcePath.Value = entry.IconSourcePath;
                        iconIndex.Value = entry.IconIndex;
                        lastSyncedAt.Value = Timestamps.Format(entry.LastSyncedAt);
                        exeNameKey.Value = entry.ExeNameKey;

                        upsert.ExecuteNonQuery();

                        if (existing.Remove(entry.ParsingKey))
                        {
                            updated++;
                        }
                        else
                        {
                            added++;
                        }
                    }
                }

                // ここまで来た時点で、渡された集合はすべて反映できている。
                // 残っている解析名が「AppFolder から消えたもの」。
                var removed = 0;
                if (existing.Count > 0)
                {
                    using var delete = connection.CreateCommand();
                    delete.Transaction = transaction;
                    delete.CommandText = "DELETE FROM app_entries WHERE parsing_key = $parsingKey;";
                    var key = delete.Parameters.Add("$parsingKey", SqliteType.Text);

                    foreach (var stale in existing)
                    {
                        key.Value = stale;
                        removed += delete.ExecuteNonQuery();
                    }
                }

                transaction.Commit();
                return new AppSyncResult(added, updated, removed);
            },
            cancellationToken);
    }

    public Task<bool> IncrementLaunchCountAsync(
        string parsingKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parsingKey);

        return _writeQueue.EnqueueAsync(
            (connection, _) =>
            {
                using var command = connection.CreateCommand();
                command.CommandText =
                    """
                    UPDATE app_entries
                    SET    launch_count = launch_count + 1
                    WHERE  parsing_key = $parsingKey;
                    """;
                command.Parameters.AddWithValue("$parsingKey", parsingKey);
                return command.ExecuteNonQuery() > 0;
            },
            cancellationToken);
    }

    public Task<int> ResetLaunchCountsAsync(CancellationToken cancellationToken = default)
    {
        return _writeQueue.EnqueueAsync(
            (connection, _) =>
            {
                using var command = connection.CreateCommand();

                // 行は消さない。消すのは走査の役目。
                command.CommandText = "UPDATE app_entries SET launch_count = 0 WHERE launch_count <> 0;";
                return command.ExecuteNonQuery();
            },
            cancellationToken);
    }

    private static HashSet<string> ReadAllKeys(SqliteConnection connection, SqliteTransaction transaction)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT parsing_key FROM app_entries;";

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
    }

    private static AppEntry Read(SqliteDataReader reader) =>
        new()
        {
            Id = reader.GetInt64(0),
            ParsingKey = reader.GetString(1),
            ParsingName = reader.GetString(2),
            DisplayName = reader.GetString(3),
            DisplayNameKey = reader.GetString(4),
            TargetPath = reader.GetString(5),
            IconSourcePath = reader.GetString(6),
            IconIndex = reader.GetInt32(7),
            LaunchCount = reader.GetInt32(8),
            LastSyncedAt = Timestamps.Parse(reader.GetString(9)),
            ExeNameKey = reader.GetString(10),
        };
}
