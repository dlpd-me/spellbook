using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Spellbook.Core.Domain;
using Spellbook.Core.Repositories;
using Spellbook.Core.Search;
using Spellbook.Core.Time;

namespace Spellbook.Data;

/// <summary>
/// <see cref="IRecentEntryRepository"/> の SQLite 実装。
/// </summary>
/// <remarks>
/// 読み取りは呼び出しごとにコネクションを開き、書き込みは <see cref="WriteQueue"/> に載せて
/// 1 本のコネクションへ直列化する。
/// </remarks>
public sealed class SqliteRecentEntryRepository : IRecentEntryRepository
{
    /// <summary>
    /// upsert。<c>last_used_date</c> は <c>CASE WHEN</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>last_used_at</c> を <c>MAX()</c> で守っているのに <c>last_used_date</c> を無条件で
    /// 上書きすると、古い日時のイベントが後から届いたときに両者が食い違う。
    /// <c>02:223</c> の SQL ブロックをそのまま写さないこと。
    /// <c>shortcut_created_at</c> は一意キーの元になるため更新しない。
    /// </para>
    /// <para>
    /// <c>link_state</c> は保持し、**<c>Missing</c>（2）のまま <c>last_used_at</c> が進んだときだけ**
    /// <c>Unknown</c>（0）へ戻す。Recent フォルダの <c>.lnk</c> は対象を開いたときに
    /// だけ書き換わるため、日時が進んだ事実が「その対象を使えた」証拠になる。存在確認はしない。
    /// <c>Exists</c> は下げない。
    /// </para>
    /// <para>
    /// **この解除条件は同期の upsert にだけ入れる。** CSV インポートは
    /// <c>CsvImportApplier.ImportUpsertSql</c> という別の SQL を使い、そちらは CSV の値を
    /// そのまま書く。
    /// </para>
    /// <para>
    /// <c>DO UPDATE SET</c> の右辺はすべて更新前の行に対して評価される。同じ文の中で先に書いた
    /// <c>last_used_at = MAX(...)</c> の結果には影響されない。
    /// </para>
    /// </remarks>
    internal const string UpsertSql =
        """
        INSERT INTO recent_entries (
            shortcut_created_date, target_path_key, target_path,
            display_name, display_name_key, target_kind, extension,
            shortcut_path, shortcut_created_at, shortcut_modified_at,
            link_description, link_working_directory, link_arguments, link_hotkey,
            link_created_at, link_modified_at, link_accessed_at,
            icon_source_path, icon_index,
            last_used_at, last_used_date, last_synced_at, link_state,
            target_visible)
        VALUES ($shortcutCreatedDate, $targetPathKey, $targetPath,
                $displayName, $displayNameKey, $targetKind, $extension,
                $shortcutPath, $shortcutCreatedAt, $shortcutModifiedAt,
                $linkDescription, $linkWorkingDirectory, $linkArguments, $linkHotkey,
                $linkCreatedAt, $linkModifiedAt, $linkAccessedAt,
                $iconSourcePath, $iconIndex,
                $lastUsedAt, $lastUsedDate, $lastSyncedAt, $linkState,
                (SELECT CASE WHEN EXISTS (
                     SELECT 1 FROM hidden_rules AS r
                     WHERE r.path_key = $targetPathKey
                        OR (r.scope = 1
                            AND substr($targetPathKey, 1, length(r.path_prefix)) = r.path_prefix)
                 ) THEN 0 ELSE 1 END))
        ON CONFLICT (shortcut_created_date, target_path_key) DO UPDATE SET
            -- target_visible はここに並べない。既存行の値はルールの追加・解除で
            -- 塗り直し済みで、上書きすると非表示が同期のたびに戻る。
            target_path            = excluded.target_path,
            display_name           = excluded.display_name,
            display_name_key       = excluded.display_name_key,
            target_kind            = excluded.target_kind,
            extension              = excluded.extension,
            shortcut_path          = excluded.shortcut_path,
            shortcut_modified_at   = excluded.shortcut_modified_at,
            link_description       = excluded.link_description,
            link_working_directory = excluded.link_working_directory,
            link_arguments         = excluded.link_arguments,
            link_hotkey            = excluded.link_hotkey,
            link_created_at        = excluded.link_created_at,
            link_modified_at       = excluded.link_modified_at,
            link_accessed_at       = excluded.link_accessed_at,
            icon_source_path       = excluded.icon_source_path,
            icon_index             = excluded.icon_index,
            last_used_at           = MAX(recent_entries.last_used_at, excluded.last_used_at),
            last_used_date         = CASE WHEN excluded.last_used_at > recent_entries.last_used_at
                                          THEN excluded.last_used_date
                                          ELSE recent_entries.last_used_date END,
            last_synced_at         = excluded.last_synced_at,
            link_state             = CASE WHEN recent_entries.link_state = 2
                                           AND excluded.last_used_at > recent_entries.last_used_at
                                          THEN 0
                                          ELSE recent_entries.link_state END;
        """;

    private const string SelectColumns =
        """
        shortcut_created_date, target_path_key, target_path,
        display_name, display_name_key, target_kind, extension,
        shortcut_path, shortcut_created_at, shortcut_modified_at,
        link_description, link_working_directory, link_arguments, link_hotkey,
        link_created_at, link_modified_at, link_accessed_at,
        icon_source_path, icon_index,
        last_used_at, last_used_date, last_synced_at, link_state
        """;

    /// <summary>全件走査のコミット単位。</summary>
    public const int CommitBatchSize = 500;

    private readonly SqliteConnectionFactory _factory;
    private readonly WriteQueue _writeQueue;

    public SqliteRecentEntryRepository(SqliteConnectionFactory factory, WriteQueue writeQueue)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _writeQueue = writeQueue ?? throw new ArgumentNullException(nameof(writeQueue));
    }

    public Task<IReadOnlyList<SearchResultItem>> SearchAsync(
        SearchQuery query,
        SearchCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var definition = SearchSqlBuilder.Build(query, cursor, limit);

        return Task.Run<IReadOnlyList<SearchResultItem>>(
            () =>
            {
                using var connection = _factory.CreateAndOpen();
                using var command = connection.CreateCommand();
                command.CommandText = definition.Sql;
                foreach (var (name, value) in definition.Parameters)
                {
                    command.Parameters.AddWithValue(name, value ?? DBNull.Value);
                }

                var items = new List<SearchResultItem>(limit);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    items.Add(new SearchResultItem
                    {
                        TargetPathKey = reader.GetString(0),
                        TargetPath = reader.GetString(1),
                        DisplayName = reader.GetString(2),
                        TargetKind = (TargetKind)reader.GetInt32(3),
                        Extension = reader.GetString(4),
                        IconSourcePath = reader.GetString(5),
                        IconIndex = reader.GetInt32(6),
                        LastUsedAt = Timestamps.Parse(reader.GetString(7)),
                        SourceCount = reader.GetInt32(8),
                    });
                }

                return items;
            },
            cancellationToken);
    }

    public Task<int> UpsertAsync(IReadOnlyList<RecentEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (entries.Count == 0)
        {
            return Task.FromResult(0);
        }

        return _writeQueue.EnqueueAsync(
            (connection, ct) =>
            {
                var written = 0;
                foreach (var chunk in entries.Chunk(CommitBatchSize))
                {
                    ct.ThrowIfCancellationRequested();

                    using var transaction = connection.BeginTransaction();
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = UpsertSql;
                    PrepareUpsertParameters(command);

                    foreach (var entry in chunk)
                    {
                        BindUpsertParameters(command, entry);
                        command.ExecuteNonQuery();
                        written++;
                    }

                    transaction.Commit();
                }

                return written;
            },
            cancellationToken);
    }

    public async IAsyncEnumerable<RecentEntry> EnumerateAllAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var connection = _factory.CreateAndOpen();
        using var command = connection.CreateCommand();

        // エクスポート順。last_used_at 降順、同値は target_path 昇順。
        command.CommandText = $"SELECT {SelectColumns} FROM recent_entries ORDER BY last_used_at DESC, target_path ASC;";

        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return Map(reader);
        }
    }

    public Task<RecentEntry?> FindAsync(
        int shortcutCreatedDate,
        string targetPathKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetPathKey);

        return Task.Run(
            () =>
            {
                using var connection = _factory.CreateAndOpen();
                return Find(connection, shortcutCreatedDate, targetPathKey);
            },
            cancellationToken);
    }

    /// <summary>同一コネクション上で 1 件取得する。CSV インポートのマージで使う。</summary>
    internal static RecentEntry? Find(SqliteConnection connection, int shortcutCreatedDate, string targetPathKey)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT {SelectColumns} FROM recent_entries "
            + "WHERE shortcut_created_date = $date AND target_path_key = $key LIMIT 1;";
        command.Parameters.AddWithValue("$date", shortcutCreatedDate);
        command.Parameters.AddWithValue("$key", targetPathKey);

        using var reader = command.ExecuteReader();
        return reader.Read() ? Map(reader) : null;
    }

    public Task UpdateLinkStateAsync(
        string targetPathKey,
        LinkState state,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetPathKey);

        return _writeQueue.EnqueueAsync(
            (connection, _) =>
            {
                using var command = connection.CreateCommand();

                // 同じ対象パスを指すレコードはすべて更新する。集約は検索時に行うため。
                command.CommandText =
                    "UPDATE recent_entries SET link_state = $state WHERE target_path_key = $key;";
                command.Parameters.AddWithValue("$state", (int)state);
                command.Parameters.AddWithValue("$key", targetPathKey);

                return command.ExecuteNonQuery();
            },
            cancellationToken);
    }

    /// <summary>
    /// <c>link_state</c> の更新を結果を待たずに登録する。
    /// </summary>
    /// <remarks>書き込みに失敗しても「開く」操作自体は成功として扱う。</remarks>
    public void UpdateLinkStateFireAndForget(string targetPathKey, LinkState state)
    {
        ArgumentNullException.ThrowIfNull(targetPathKey);

        _writeQueue.EnqueueFireAndForget(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE recent_entries SET link_state = $state WHERE target_path_key = $key;";
            command.Parameters.AddWithValue("$state", (int)state);
            command.Parameters.AddWithValue("$key", targetPathKey);
            command.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// 詳細パネルの 1 対象分を取る。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 問い合わせは 2 回に分ける。1 回目で新しい順に上限まで取り、2 回目で総数と最古の日時を数える。
    /// 窓関数で 1 回にまとめることもできるが、読む側が SQL を追いにくくなる割に、
    /// 対象パス 1 つ分の問い合わせでは差が出ない。
    /// </para>
    /// <para>
    /// 最古の日時に <c>MIN</c> を使えるのは、日時列が固定長で辞書順と時刻順が一致するため
    /// （<c>Timestamps.StorageLength</c>）。並び替えも同じ前提に立っている。
    /// </para>
    /// </remarks>
    public Task<TargetDetail?> GetDetailAsync(string targetPathKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetPathKey);

        return Task.Run<TargetDetail?>(
            () =>
            {
                using var connection = _factory.CreateAndOpen();

                var recent = new List<RecentEntry>(TargetDetail.ShortcutLimit);

                using (var command = connection.CreateCommand())
                {
                    // 同じ対象パスのレコードは 1 日 1 件。新しい順に上限まで。
                    command.CommandText =
                        $"SELECT {SelectColumns} FROM recent_entries "
                        + "WHERE target_path_key = $key "
                        + "ORDER BY last_used_at DESC, shortcut_created_date DESC "
                        + "LIMIT $limit;";
                    command.Parameters.AddWithValue("$key", targetPathKey);
                    command.Parameters.AddWithValue("$limit", TargetDetail.ShortcutLimit);

                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        recent.Add(Map(reader));
                    }
                }

                if (recent.Count == 0)
                {
                    return null;
                }

                using (var command = connection.CreateCommand())
                {
                    command.CommandText =
                        "SELECT COUNT(*), MIN(last_used_at) FROM recent_entries WHERE target_path_key = $key;";
                    command.Parameters.AddWithValue("$key", targetPathKey);

                    using var reader = command.ExecuteReader();
                    reader.Read();

                    return new TargetDetail
                    {
                        // 表示に使うのは last_used_at が最大の行。一覧の 1 行が選ぶ行と同じにする。
                        Latest = recent[0],
                        RecentShortcuts = recent,
                        TotalShortcutCount = reader.GetInt32(0),
                        OldestUsedAt = Timestamps.Parse(reader.GetString(1)),
                    };
                }
            },
            cancellationToken);
    }
    public Task<long> CountAsync(CancellationToken cancellationToken = default) =>
        Task.Run(
            () =>
            {
                using var connection = _factory.CreateAndOpen();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM recent_entries;";
                return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            },
            cancellationToken);

    internal static void PrepareUpsertParameters(SqliteCommand command)
    {
        foreach (var name in new[]
                 {
                     "$shortcutCreatedDate", "$targetPathKey", "$targetPath",
                     "$displayName", "$displayNameKey", "$targetKind", "$extension",
                     "$shortcutPath", "$shortcutCreatedAt", "$shortcutModifiedAt",
                     "$linkDescription", "$linkWorkingDirectory", "$linkArguments", "$linkHotkey",
                     "$linkCreatedAt", "$linkModifiedAt", "$linkAccessedAt",
                     "$iconSourcePath", "$iconIndex",
                     "$lastUsedAt", "$lastUsedDate", "$lastSyncedAt", "$linkState",
                 })
        {
            command.Parameters.Add(new SqliteParameter(name, DBNull.Value));
        }
    }

    internal static void BindUpsertParameters(SqliteCommand command, RecentEntry entry)
    {
        command.Parameters["$shortcutCreatedDate"].Value = entry.ShortcutCreatedDate;
        command.Parameters["$targetPathKey"].Value = entry.TargetPathKey;
        command.Parameters["$targetPath"].Value = entry.TargetPath;
        command.Parameters["$displayName"].Value = entry.DisplayName;
        command.Parameters["$displayNameKey"].Value = entry.DisplayNameKey;
        command.Parameters["$targetKind"].Value = (int)entry.TargetKind;
        command.Parameters["$extension"].Value = entry.Extension;
        command.Parameters["$shortcutPath"].Value = entry.ShortcutPath;
        command.Parameters["$shortcutCreatedAt"].Value = Timestamps.Format(entry.ShortcutCreatedAt);
        command.Parameters["$shortcutModifiedAt"].Value = Timestamps.Format(entry.ShortcutModifiedAt);
        command.Parameters["$linkDescription"].Value = entry.LinkDescription;
        command.Parameters["$linkWorkingDirectory"].Value = entry.LinkWorkingDirectory;
        command.Parameters["$linkArguments"].Value = entry.LinkArguments;
        command.Parameters["$linkHotkey"].Value = entry.LinkHotkey;
        command.Parameters["$linkCreatedAt"].Value = FormatOptional(entry.LinkCreatedAt);
        command.Parameters["$linkModifiedAt"].Value = FormatOptional(entry.LinkModifiedAt);
        command.Parameters["$linkAccessedAt"].Value = FormatOptional(entry.LinkAccessedAt);
        command.Parameters["$iconSourcePath"].Value = entry.IconSourcePath;
        command.Parameters["$iconIndex"].Value = entry.IconIndex;
        command.Parameters["$lastUsedAt"].Value = Timestamps.Format(entry.LastUsedAt);
        command.Parameters["$lastUsedDate"].Value = entry.LastUsedDate;
        command.Parameters["$lastSyncedAt"].Value = Timestamps.Format(entry.LastSyncedAt);
        command.Parameters["$linkState"].Value = (int)entry.LinkState;
    }

    private static object FormatOptional(DateTimeOffset? value) =>
        value is null ? DBNull.Value : Timestamps.Format(value.Value);

    private static RecentEntry Map(SqliteDataReader reader) =>
        new()
        {
            ShortcutCreatedDate = reader.GetInt32(0),
            TargetPathKey = reader.GetString(1),
            TargetPath = reader.GetString(2),
            DisplayName = reader.GetString(3),
            DisplayNameKey = reader.GetString(4),
            TargetKind = (TargetKind)reader.GetInt32(5),
            Extension = reader.GetString(6),
            ShortcutPath = reader.GetString(7),
            ShortcutCreatedAt = Timestamps.Parse(reader.GetString(8)),
            ShortcutModifiedAt = Timestamps.Parse(reader.GetString(9)),
            LinkDescription = reader.GetString(10),
            LinkWorkingDirectory = reader.GetString(11),
            LinkArguments = reader.GetString(12),
            LinkHotkey = reader.GetInt32(13),
            LinkCreatedAt = ReadOptional(reader, 14),
            LinkModifiedAt = ReadOptional(reader, 15),
            LinkAccessedAt = ReadOptional(reader, 16),
            IconSourcePath = reader.GetString(17),
            IconIndex = reader.GetInt32(18),
            LastUsedAt = Timestamps.Parse(reader.GetString(19)),
            LastUsedDate = reader.GetInt32(20),
            LastSyncedAt = Timestamps.Parse(reader.GetString(21)),
            LinkState = (LinkState)reader.GetInt32(22),
        };

    private static DateTimeOffset? ReadOptional(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Timestamps.Parse(reader.GetString(ordinal));
}
