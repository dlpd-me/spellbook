using Spellbook.Data.Schema;
using Xunit;

namespace Spellbook.Data.Tests;

/// <summary>接続・PRAGMA・スキーマ・移行のテスト。</summary>
public sealed class SchemaTests
{
    [Fact]
    public void ConnectionString_HasNoSharedCache()
    {
        // 共有キャッシュはテーブルレベルのロックになり、
        // 読み書きの分離が成立しなくなる。
        var factory = new SqliteConnectionFactory(@"C:\temp\recent.db");

        Assert.DoesNotContain("Cache", factory.ConnectionString, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Mode=ReadWriteCreate", factory.ConnectionString, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartupPragmas_AreApplied()
    {
        await using var database = TestDatabase.CreateWithSchema();
        using var connection = database.OpenConnection();

        Assert.Equal("wal", ReadPragma(connection, "journal_mode").ToLowerInvariant());
        Assert.Equal("1", ReadPragma(connection, "synchronous"));   // NORMAL
        Assert.Equal("1", ReadPragma(connection, "foreign_keys"));
    }

    [Fact]
    public async Task Schema_CreatesTablesAndIndexes()
    {
        await using var database = TestDatabase.CreateWithSchema();
        using var connection = database.OpenConnection();

        var objects = ReadNames(connection, "SELECT name FROM sqlite_master WHERE type IN ('table','index');");

        Assert.Contains("recent_entries", objects);
        Assert.Contains("app_meta", objects);
        Assert.Contains("ux_recent_entries_identity", objects);
        Assert.Contains("ix_recent_entries_last_used", objects);
        Assert.Contains("ix_recent_entries_path_key", objects);
        Assert.Contains("ix_recent_entries_filter", objects);
    }

    [Fact]
    public async Task Schema_DoesNotUseAutoincrement()
    {
        // AUTOINCREMENT は sqlite_sequence を作るだけで利点がない。
        await using var database = TestDatabase.CreateWithSchema();
        using var connection = database.OpenConnection();

        var sql = ReadNames(connection, "SELECT sql FROM sqlite_master WHERE name = 'recent_entries';").Single();
        Assert.DoesNotContain("AUTOINCREMENT", sql, StringComparison.OrdinalIgnoreCase);

        var tables = ReadNames(connection, "SELECT name FROM sqlite_master WHERE type = 'table';");
        Assert.DoesNotContain("sqlite_sequence", tables);
    }

    [Fact]
    public async Task Migrate_CreatesFromEmptyDatabase()
    {
        await using var database = TestDatabase.CreateEmpty();
        using var connection = database.OpenConnection();

        var result = SchemaMigrator.Migrate(connection);

        Assert.Equal(SchemaMigrationOutcome.Created, result.Outcome);
        Assert.Equal(0, result.FromVersion);
        Assert.Equal(SchemaDefinition.CurrentVersion, result.ToVersion);
        Assert.False(result.IsReadOnly);
        Assert.Equal(SchemaDefinition.CurrentVersion, SchemaMigrator.ReadUserVersion(connection));
    }

    [Fact]
    public async Task Migrate_IsIdempotent()
    {
        await using var database = TestDatabase.CreateWithSchema();
        using var connection = database.OpenConnection();

        var result = SchemaMigrator.Migrate(connection);

        Assert.Equal(SchemaMigrationOutcome.UpToDate, result.Outcome);
    }

    [Fact]
    public async Task Migrate_WritesSchemaVersionToAppMeta()
    {
        // user_version が判定に使う正。app_meta は可読性のための冗長保持。
        await using var database = TestDatabase.CreateWithSchema();
        using var connection = database.OpenConnection();

        Assert.Equal(
            SchemaDefinition.CurrentVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
            SchemaMigrator.ReadAppMeta(connection, SchemaDefinition.SchemaVersionKey));
    }

    [Fact]
    public async Task Migrate_NewerDatabaseFallsBackToReadOnly()
    {
        // 古い版が新しいスキーマへ書き込むとデータを壊す。
        await using var database = TestDatabase.CreateWithSchema();
        using var connection = database.OpenConnection();
        SqliteConnectionFactory.Execute(connection, $"PRAGMA user_version={SchemaDefinition.CurrentVersion + 1};");

        var result = SchemaMigrator.Migrate(connection);

        Assert.Equal(SchemaMigrationOutcome.ReadOnlyNewerVersion, result.Outcome);
        Assert.True(result.IsReadOnly);

        // 版を書き換えていないこと。
        Assert.Equal(SchemaDefinition.CurrentVersion + 1, SchemaMigrator.ReadUserVersion(connection));
    }

    [Fact]
    public async Task QuickCheck_PassesOnHealthyDatabase()
    {
        await using var database = TestDatabase.CreateWithSchema();
        using var connection = database.OpenConnection();

        Assert.True(SqliteConnectionFactory.QuickCheck(connection));
    }

    private static string ReadPragma(Microsoft.Data.Sqlite.SqliteConnection connection, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA {name};";
        return command.ExecuteScalar()?.ToString() ?? string.Empty;
    }

    private static List<string> ReadNames(Microsoft.Data.Sqlite.SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        var names = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }
}
