using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Spellbook.Data.Schema;

/// <summary>スキーマ移行の結果。</summary>
public enum SchemaMigrationOutcome
{
    /// <summary>すでに現在版だった。</summary>
    UpToDate,

    /// <summary>空の DB にスキーマを作成した。</summary>
    Created,

    /// <summary>旧版から現在版へ移行した。</summary>
    Migrated,

    /// <summary>
    /// 現在版より新しい DB だった。移行せず読み取り専用で動作する。
    /// </summary>
    ReadOnlyNewerVersion,
}

/// <param name="Outcome">結果。</param>
/// <param name="FromVersion">開いた時点の <c>user_version</c>。</param>
/// <param name="ToVersion">処理後の <c>user_version</c>。</param>
public sealed record SchemaMigrationResult(SchemaMigrationOutcome Outcome, int FromVersion, int ToVersion)
{
    /// <summary>書き込みを一切行ってはいけない状態か。</summary>
    public bool IsReadOnly => Outcome == SchemaMigrationOutcome.ReadOnlyNewerVersion;
}

/// <summary>
/// <c>user_version</c> によるスキーマ移行。
/// </summary>
/// <remarks>
/// 判定は <c>user_version</c> を使い、<c>app_meta.schema_version</c> は可読性のための冗長保持とする。
/// 版ごとの移行を昇順に 1 トランザクションで適用する。
/// </remarks>
public static class SchemaMigrator
{
    /// <summary>
    /// 版ごとの移行スクリプト。キーは「この版へ上げる」の版番号。
    /// </summary>
    /// <remarks>
    /// 版 1 は新規作成のため <see cref="SchemaDefinition.CreateVersion1"/> を使う。
    /// 版 2 以降を足すときはここへ追加し、既存の要素は書き換えない。
    /// </remarks>
    private static readonly SortedDictionary<int, string> Migrations = new()
    {
        [1] = SchemaDefinition.CreateVersion1,
        [2] = SchemaDefinition.CreateVersion2,
        [3] = SchemaDefinition.CreateVersion3,
        [4] = SchemaDefinition.CreateVersion4,
        [5] = SchemaDefinition.CreateVersion5,
    };

    public static SchemaMigrationResult Migrate(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var currentVersion = ReadUserVersion(connection);

        if (currentVersion > SchemaDefinition.CurrentVersion)
        {
            // 新しい版の DB へ古いアプリが書き込むとデータを壊す。書き込みを一切止める。
            return new SchemaMigrationResult(
                SchemaMigrationOutcome.ReadOnlyNewerVersion, currentVersion, currentVersion);
        }

        if (currentVersion == SchemaDefinition.CurrentVersion)
        {
            return new SchemaMigrationResult(
                SchemaMigrationOutcome.UpToDate, currentVersion, currentVersion);
        }

        using var transaction = connection.BeginTransaction();

        foreach (var (version, script) in Migrations)
        {
            if (version <= currentVersion)
            {
                continue;
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = script;
            command.ExecuteNonQuery();
        }

        WriteAppMeta(connection, transaction, SchemaDefinition.SchemaVersionKey,
            SchemaDefinition.CurrentVersion.ToString(CultureInfo.InvariantCulture));

        transaction.Commit();

        // user_version は PRAGMA のためパラメータを使えない。値は定数なので注入の余地はない。
        SqliteConnectionFactory.Execute(
            connection, $"PRAGMA user_version={SchemaDefinition.CurrentVersion};");

        return new SchemaMigrationResult(
            currentVersion == 0 ? SchemaMigrationOutcome.Created : SchemaMigrationOutcome.Migrated,
            currentVersion,
            SchemaDefinition.CurrentVersion);
    }

    public static int ReadUserVersion(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";

        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary><c>app_meta</c> の値を読む。無ければ <c>null</c>。</summary>
    public static string? ReadAppMeta(SqliteConnection connection, string key)
    {
        ArgumentNullException.ThrowIfNull(connection);

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM app_meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);

        return command.ExecuteScalar() as string;
    }

    public static void WriteAppMeta(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string key,
        string value)
    {
        ArgumentNullException.ThrowIfNull(connection);

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            INSERT INTO app_meta (key, value) VALUES ($key, $value)
            ON CONFLICT (key) DO UPDATE SET value = excluded.value;
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }
}
