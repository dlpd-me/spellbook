using Microsoft.Data.Sqlite;
using Spellbook.Core.Domain;
using Spellbook.Core.Repositories;

namespace Spellbook.Data;

/// <summary>
/// <see cref="IFavoriteRepository"/> の SQLite 実装。
/// </summary>
/// <remarks>
/// <para>
/// **絞り込みはここでやらない。**全件を並び順で返し、当てるのは呼び出し側
/// （<c>FavoriteFilter</c>）。お気に入りは全件をメモリに載せる規模で、並びも利用者の
/// 指定なので、絞り込みのたびに問い合わせる理由が無い。タグの照合規則を
/// <see cref="FavoriteTags"/> の 1 か所に閉じ込められる利点もある。
/// </para>
/// <para>
/// 並び替えは**隣と <c>sort_order</c> を入れ替えるだけ。**全件を振り直さないので、
/// 値の連続性は保証されない。
/// </para>
/// </remarks>
public sealed class SqliteFavoriteRepository : IFavoriteRepository
{
    private const string SelectColumns =
        "id, display_name, display_name_key, target_path, target_path_key, " +
        "target_kind, tags, sort_order, is_missing";

    private readonly SqliteConnectionFactory _factory;
    private readonly WriteQueue _writeQueue;

    public SqliteFavoriteRepository(SqliteConnectionFactory factory, WriteQueue writeQueue)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _writeQueue = writeQueue ?? throw new ArgumentNullException(nameof(writeQueue));
    }

    public Task<IReadOnlyList<FavoriteEntry>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<FavoriteEntry>>(
            () =>
            {
                using var connection = _factory.CreateAndOpen();
                using var command = connection.CreateCommand();

                // 同じ sort_order が並んでも順序が揺れないよう id で安定させる。
                command.CommandText =
                    $"SELECT {SelectColumns} FROM favorites ORDER BY sort_order ASC, id ASC;";

                var entries = new List<FavoriteEntry>();
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    entries.Add(Read(reader));
                }

                return entries;
            },
            cancellationToken);

    public Task<long> CountAsync(CancellationToken cancellationToken = default) =>
        Task.Run(
            () =>
            {
                using var connection = _factory.CreateAndOpen();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM favorites;";

                return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            },
            cancellationToken);

    public Task<FavoriteEntry> AddAsync(FavoriteEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return _writeQueue.EnqueueAsync(
            (connection, _) =>
            {
                using var transaction = connection.BeginTransaction();

                // 末尾に置く。1 件も無ければ 0 から始める。
                var order = NextSortOrder(connection, transaction);
                var (tags, tagsKey) = FavoriteTags.Pack(entry.Tags);

                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText =
                    """
                    INSERT INTO favorites (
                        display_name, display_name_key, target_path, target_path_key,
                        target_kind, tags, tags_key, sort_order, is_missing)
                    VALUES ($name, $nameKey, $path, $pathKey, $kind, $tags, $tagsKey, $order, $missing)
                    RETURNING id;
                    """;

                Bind(command, entry, tags, tagsKey);
                command.Parameters.AddWithValue("$order", order);

                var id = Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
                transaction.Commit();

                return entry with { Id = id, SortOrder = order };
            },
            cancellationToken);
    }

    public Task<bool> UpdateAsync(FavoriteEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return _writeQueue.EnqueueAsync(
            (connection, _) =>
            {
                var (tags, tagsKey) = FavoriteTags.Pack(entry.Tags);

                using var command = connection.CreateCommand();

                // sort_order は触らない。編集で並びが動くと、直した覚えのない場所へ移る。
                command.CommandText =
                    """
                    UPDATE favorites SET
                        display_name     = $name,
                        display_name_key = $nameKey,
                        target_path      = $path,
                        target_path_key  = $pathKey,
                        target_kind      = $kind,
                        tags             = $tags,
                        tags_key         = $tagsKey,
                        is_missing       = $missing
                    WHERE id = $id;
                    """;

                Bind(command, entry, tags, tagsKey);
                command.Parameters.AddWithValue("$id", entry.Id);

                return command.ExecuteNonQuery() > 0;
            },
            cancellationToken);
    }

    public Task<bool> RemoveAsync(long id, CancellationToken cancellationToken = default) =>
        _writeQueue.EnqueueAsync(
            (connection, _) =>
            {
                using var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM favorites WHERE id = $id;";
                command.Parameters.AddWithValue("$id", id);

                return command.ExecuteNonQuery() > 0;
            },
            cancellationToken);

    public Task<bool> MoveAsync(long id, int delta, CancellationToken cancellationToken = default)
    {
        if (delta == 0)
        {
            return Task.FromResult(false);
        }

        return _writeQueue.EnqueueAsync(
            (connection, _) =>
            {
                using var transaction = connection.BeginTransaction();

                // **隣と入れ替えるだけ。**全件の振り直しはしない。
                // 「隣」は sort_order と id の複合で決める。同じ sort_order が並んでも
                // 一覧の並び（ORDER BY sort_order, id）と食い違わない。
                var self = FindOrder(connection, transaction, id);
                if (self is not { } current)
                {
                    return false;
                }

                var neighbour = FindNeighbour(connection, transaction, current, delta < 0);
                if (neighbour is not { } other)
                {
                    // 端にいる。呼び出し側はボタンを淡くする。
                    return false;
                }

                Swap(connection, transaction, current, other);
                transaction.Commit();
                return true;
            },
            cancellationToken);
    }

    public Task SetMissingAsync(long id, bool isMissing, CancellationToken cancellationToken = default) =>
        _writeQueue.EnqueueAsync<object?>(
            (connection, _) =>
            {
                using var command = connection.CreateCommand();
                command.CommandText = "UPDATE favorites SET is_missing = $missing WHERE id = $id;";
                command.Parameters.AddWithValue("$missing", isMissing ? 1 : 0);
                command.Parameters.AddWithValue("$id", id);
                command.ExecuteNonQuery();

                return null;
            },
            cancellationToken);

    public Task ReplaceAllAsync(
        IReadOnlyList<FavoriteEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        return _writeQueue.EnqueueAsync<object?>(
            (connection, _) =>
            {
                using var transaction = connection.BeginTransaction();

                using (var clear = connection.CreateCommand())
                {
                    clear.Transaction = transaction;
                    clear.CommandText = "DELETE FROM favorites;";
                    clear.ExecuteNonQuery();
                }

                var order = 0;
                foreach (var entry in entries)
                {
                    var (tags, tagsKey) = FavoriteTags.Pack(entry.Tags);

                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText =
                        """
                        INSERT INTO favorites (
                            display_name, display_name_key, target_path, target_path_key,
                            target_kind, tags, tags_key, sort_order, is_missing)
                        VALUES ($name, $nameKey, $path, $pathKey, $kind, $tags, $tagsKey, $order, $missing);
                        """;

                    Bind(command, entry, tags, tagsKey);

                    // 並びは渡された順。読み込んだ CSV の行順がそのまま並びになる。
                    command.Parameters.AddWithValue("$order", order++);
                    command.ExecuteNonQuery();
                }

                transaction.Commit();
                return null;
            },
            cancellationToken);
    }

    private static void Bind(SqliteCommand command, FavoriteEntry entry, string tags, string tagsKey)
    {
        command.Parameters.AddWithValue("$name", entry.DisplayName);
        command.Parameters.AddWithValue("$nameKey", entry.DisplayNameKey);
        command.Parameters.AddWithValue("$path", entry.TargetPath);
        command.Parameters.AddWithValue("$pathKey", entry.TargetPathKey);
        command.Parameters.AddWithValue("$kind", (int)entry.TargetKind);
        command.Parameters.AddWithValue("$tags", tags);
        command.Parameters.AddWithValue("$tagsKey", tagsKey);
        command.Parameters.AddWithValue("$missing", entry.IsMissing ? 1 : 0);
    }

    private static FavoriteEntry Read(SqliteDataReader reader) =>
        new()
        {
            Id = reader.GetInt64(0),
            DisplayName = reader.GetString(1),
            DisplayNameKey = reader.GetString(2),
            TargetPath = reader.GetString(3),
            TargetPathKey = reader.GetString(4),
            TargetKind = (TargetKind)reader.GetInt32(5),
            Tags = FavoriteTags.Unpack(reader.GetString(6)),
            SortOrder = reader.GetInt32(7),
            IsMissing = reader.GetInt32(8) != 0,
        };

    private static int NextSortOrder(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COALESCE(MAX(sort_order), -1) + 1 FROM favorites;";

        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>並びの位置。<c>sort_order</c> と <c>id</c> の複合で表す。</summary>
    private readonly record struct Position(long Id, int SortOrder);

    private static Position? FindOrder(SqliteConnection connection, SqliteTransaction transaction, long id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT sort_order FROM favorites WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);

        return command.ExecuteScalar() is { } value
            ? new Position(id, Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture))
            : null;
    }

    private static Position? FindNeighbour(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Position current,
        bool upwards)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;

        // 一覧の並び（sort_order, id）で 1 つ手前／次の行を取る。
        command.CommandText = upwards
            ? """
              SELECT id, sort_order FROM favorites
              WHERE  sort_order < $order OR (sort_order = $order AND id < $id)
              ORDER BY sort_order DESC, id DESC
              LIMIT 1;
              """
            : """
              SELECT id, sort_order FROM favorites
              WHERE  sort_order > $order OR (sort_order = $order AND id > $id)
              ORDER BY sort_order ASC, id ASC
              LIMIT 1;
              """;

        command.Parameters.AddWithValue("$order", current.SortOrder);
        command.Parameters.AddWithValue("$id", current.Id);

        using var reader = command.ExecuteReader();
        return reader.Read() ? new Position(reader.GetInt64(0), reader.GetInt32(1)) : null;
    }

    /// <summary>
    /// 2 件の <c>sort_order</c> を入れ替える。
    /// </summary>
    /// <remarks>
    /// **同じ値だったときは入れ替えても動かない。**その場合だけ、動かす側へ隣の値から
    /// 1 ずらした値を入れて順序を確定させる。値の連続性は保証しないので、
    /// 空きができても構わない。
    /// </remarks>
    private static void Swap(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Position current,
        Position other)
    {
        var (selfOrder, otherOrder) = current.SortOrder == other.SortOrder
            ? (other.SortOrder + (current.Id > other.Id ? -1 : 1), other.SortOrder)
            : (other.SortOrder, current.SortOrder);

        Write(current.Id, selfOrder);
        Write(other.Id, otherOrder);

        void Write(long id, int order)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE favorites SET sort_order = $order WHERE id = $id;";
            command.Parameters.AddWithValue("$order", order);
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        }
    }
}
