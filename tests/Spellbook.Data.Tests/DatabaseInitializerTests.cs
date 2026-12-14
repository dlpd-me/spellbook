using Microsoft.Data.Sqlite;
using Spellbook.Core.Search;
using Spellbook.Data.Schema;
using Xunit;

namespace Spellbook.Data.Tests;

/// <summary>破損検知とリセットのテスト。</summary>
public sealed class DatabaseInitializerTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 8, 9, 13, 12, 33, TimeSpan.FromHours(9));

    [Fact]
    public async Task EmptyPath_CreatesDatabase()
    {
        await using var db = TestDatabase.CreateEmpty();

        var result = DatabaseInitializer.Open(db.Factory, Now);

        Assert.Equal(DatabaseOpenOutcome.Opened, result.Outcome);
        Assert.Equal(SchemaMigrationOutcome.Created, result.Migration!.Outcome);
        Assert.True(result.FullScanRequired);
        Assert.False(result.IsReadOnly);
    }

    [Fact]
    public async Task HealthyDatabase_IsOpenedAsIs()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync([TestDatabase.Entry()]);

        var result = DatabaseInitializer.Open(db.Factory, Now);

        Assert.Equal(DatabaseOpenOutcome.Opened, result.Outcome);
        Assert.Null(result.QuarantinedPath);
        Assert.Equal(1, await db.Repository.CountAsync());
    }

    [Fact]
    public async Task CorruptedHeader_IsQuarantinedAndRecreated()
    {
        await using var db = TestDatabase.CreateEmpty();

        // 一度作ってから先頭を壊す。SQLite のヘッダは先頭 100 バイト。
        DatabaseInitializer.Open(db.Factory, Now);
        CorruptHeader(db.DatabasePath);

        var result = DatabaseInitializer.Open(db.Factory, Now);

        Assert.Equal(DatabaseOpenOutcome.RecreatedAfterCorruption, result.Outcome);
        Assert.NotNull(result.QuarantinedPath);
        Assert.True(File.Exists(result.QuarantinedPath), "退避ファイルが残っていること。原因調査に使う。");
        Assert.True(result.FullScanRequired);

        // 作り直した DB がそのまま使えること。
        await db.Repository.UpsertAsync([TestDatabase.Entry()]);
        Assert.Single(await db.Repository.SearchAsync(SearchQuery.Empty, null, 10));
    }

    [Fact]
    public async Task QuarantinedFiles_AreCappedAtThree()
    {
        await using var db = TestDatabase.CreateEmpty();

        for (var i = 0; i < 5; i++)
        {
            DatabaseInitializer.Open(db.Factory, Now.AddMinutes(i));
            SqliteConnection.ClearAllPools();
            CorruptHeader(db.DatabasePath);
        }

        DatabaseInitializer.Open(db.Factory, Now.AddMinutes(5));

        var quarantined = Directory
            .GetFiles(Path.GetDirectoryName(db.DatabasePath)!, "recent.db.corrupt-*")
            .Where(p => !p.EndsWith("-wal", StringComparison.Ordinal) && !p.EndsWith("-shm", StringComparison.Ordinal))
            .ToArray();

        Assert.Equal(DatabaseInitializer.MaxQuarantinedFiles, quarantined.Length);
    }

    [Fact]
    public async Task NewerSchemaVersion_FallsBackToReadOnly()
    {
        await using var db = TestDatabase.CreateWithSchema();
        using (var connection = db.OpenConnection())
        {
            SqliteConnectionFactory.Execute(
                connection, $"PRAGMA user_version={SchemaDefinition.CurrentVersion + 1};");
        }

        var result = DatabaseInitializer.Open(db.Factory, Now);

        Assert.Equal(DatabaseOpenOutcome.ReadOnly, result.Outcome);
        Assert.True(result.IsReadOnly);

        // 読み取り専用では全件走査を実行しない。
        Assert.False(result.FullScanRequired);

        // 退避も再作成もしない。データはそのまま残す。
        Assert.Null(result.QuarantinedPath);
    }

    [Fact]
    public void SqliteBusy_IsNotTreatedAsCorruption()
    {
        // ロックは busy_timeout の範囲で再試行する対象であって、破損ではない。
        var busy = CreateSqliteException(5);
        var corrupt = CreateSqliteException(11);
        var notADatabase = CreateSqliteException(26);
        var cantOpen = CreateSqliteException(14);

        Assert.False(DatabaseInitializer.IsCorruption(busy));
        Assert.True(DatabaseInitializer.IsCorruption(corrupt));
        Assert.True(DatabaseInitializer.IsCorruption(notADatabase));
        Assert.True(DatabaseInitializer.IsCorruption(cantOpen));
    }

    [Fact]
    public void UnrelatedException_IsNotTreatedAsCorruption() =>
        Assert.False(DatabaseInitializer.IsCorruption(new InvalidOperationException()));

    private static SqliteException CreateSqliteException(int errorCode) =>
        new("test", errorCode, errorCode);

    private static void CorruptHeader(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
        stream.Write(new byte[100]);
    }
}
