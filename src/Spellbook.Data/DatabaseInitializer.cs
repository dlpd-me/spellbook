using System.Globalization;
using Microsoft.Data.Sqlite;
using Spellbook.Data.Schema;

namespace Spellbook.Data;

/// <summary>DB を開いた結果。</summary>
public enum DatabaseOpenOutcome
{
    /// <summary>そのまま開けた。</summary>
    Opened,

    /// <summary>破損していたため退避して作り直した。全件走査で再構築する。</summary>
    RecreatedAfterCorruption,

    /// <summary>現在版より新しい DB だった。読み取り専用で動作する。</summary>
    ReadOnly,

    /// <summary>再作成にも失敗した。検索機能を無効化する。</summary>
    Failed,
}

/// <param name="Outcome">結果。</param>
/// <param name="Migration">移行の結果。開けなかった場合は <c>null</c>。</param>
/// <param name="QuarantinedPath">退避したファイルのパス。退避していなければ <c>null</c>。</param>
/// <param name="Error">失敗の原因。</param>
public sealed record DatabaseOpenResult(
    DatabaseOpenOutcome Outcome,
    SchemaMigrationResult? Migration,
    string? QuarantinedPath,
    Exception? Error)
{
    /// <summary>起動時に全件走査を実行する必要があるか。</summary>
    public bool FullScanRequired => Outcome is DatabaseOpenOutcome.Opened or DatabaseOpenOutcome.RecreatedAfterCorruption;

    /// <summary>書き込みを一切行ってはいけない状態か。</summary>
    public bool IsReadOnly => Outcome is DatabaseOpenOutcome.ReadOnly or DatabaseOpenOutcome.Failed;
}

/// <summary>
/// 起動時に DB を開き、破損していれば退避して作り直す。
/// </summary>
/// <remarks>
/// DB は Recent Files から再生成できる派生データのため、修復は試みない。
/// </remarks>
public static class DatabaseInitializer
{
    /// <summary>残す退避ファイルの数。超えたら古いものから削除する。</summary>
    public const int MaxQuarantinedFiles = 3;

    private const int SqliteCorrupt = 11;
    private const int SqliteCantOpen = 14;
    private const int SqliteNotADatabase = 26;

    /// <summary>
    /// <c>SQLITE_BUSY</c> は破損として扱わない。<c>busy_timeout</c> の範囲で再試行される。
    /// </summary>
    private const int SqliteBusy = 5;

    public static DatabaseOpenResult Open(SqliteConnectionFactory factory, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(factory);

        try
        {
            var migration = OpenAndMigrate(factory);
            return new DatabaseOpenResult(
                migration.IsReadOnly ? DatabaseOpenOutcome.ReadOnly : DatabaseOpenOutcome.Opened,
                migration,
                QuarantinedPath: null,
                Error: null);
        }
        catch (Exception ex) when (IsCorruption(ex))
        {
            return Recreate(factory, now, ex);
        }
    }

    private static SchemaMigrationResult OpenAndMigrate(SqliteConnectionFactory factory)
    {
        using var connection = factory.CreateAndOpen();

        if (!SqliteConnectionFactory.QuickCheck(connection))
        {
            throw new RepositoryException("PRAGMA quick_check が ok を返しませんでした。");
        }

        return SchemaMigrator.Migrate(connection);
    }

    private static DatabaseOpenResult Recreate(
        SqliteConnectionFactory factory,
        DateTimeOffset now,
        Exception cause)
    {
        // ここへ来る時点で OpenAndMigrate のコネクションは using を抜けて閉じている。
        // プーリングを切ってあるため（SqliteConnectionFactory）、閉じた時点でファイルの掴みも外れる。
        string? quarantinedPath;
        try
        {
            quarantinedPath = QuarantineOrDelete(factory.DatabasePath, now);
            PruneQuarantined(factory.DatabasePath);
        }
        catch (Exception ex)
        {
            return new DatabaseOpenResult(DatabaseOpenOutcome.Failed, null, null, ex);
        }

        try
        {
            var migration = OpenAndMigrate(factory);
            return new DatabaseOpenResult(
                DatabaseOpenOutcome.RecreatedAfterCorruption, migration, quarantinedPath, cause);
        }
        catch (Exception ex)
        {
            return new DatabaseOpenResult(DatabaseOpenOutcome.Failed, null, quarantinedPath, ex);
        }
    }

    /// <summary>
    /// DB ファイルを退避する。改名に失敗したら削除を試みる。
    /// </summary>
    /// <returns>退避先のパス。削除した場合は <c>null</c>。</returns>
    private static string? QuarantineOrDelete(string databasePath, DateTimeOffset now)
    {
        var suffix = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var quarantinedPath = $"{databasePath}.corrupt-{suffix}";

        try
        {
            MoveIfExists(databasePath, quarantinedPath);
            MoveIfExists(databasePath + "-wal", quarantinedPath + "-wal");
            MoveIfExists(databasePath + "-shm", quarantinedPath + "-shm");
            return quarantinedPath;
        }
        catch (IOException)
        {
            DeleteIfExists(databasePath);
            DeleteIfExists(databasePath + "-wal");
            DeleteIfExists(databasePath + "-shm");
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            DeleteIfExists(databasePath);
            DeleteIfExists(databasePath + "-wal");
            DeleteIfExists(databasePath + "-shm");
            return null;
        }
    }

    /// <summary>退避ファイルが上限を超えたら古いものから削除する。</summary>
    private static void PruneQuarantined(string databasePath)
    {
        var directory = Path.GetDirectoryName(databasePath);
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        var prefix = Path.GetFileName(databasePath) + ".corrupt-";

        // -wal / -shm を数に入れないよう、本体だけを対象にする。
        var quarantined = new DirectoryInfo(directory)
            .GetFiles(prefix + "*")
            .Where(f => !f.Name.EndsWith("-wal", StringComparison.Ordinal)
                        && !f.Name.EndsWith("-shm", StringComparison.Ordinal))
            .OrderByDescending(f => f.Name, StringComparer.Ordinal)
            .Skip(MaxQuarantinedFiles)
            .ToArray();

        foreach (var file in quarantined)
        {
            DeleteIfExists(file.FullName);
            DeleteIfExists(file.FullName + "-wal");
            DeleteIfExists(file.FullName + "-shm");
        }
    }

    /// <summary>破損として扱う例外か。ロック（<c>SQLITE_BUSY</c>）は含めない。</summary>
    internal static bool IsCorruption(Exception exception) =>
        exception switch
        {
            SqliteException { SqliteErrorCode: SqliteBusy } => false,
            SqliteException { SqliteErrorCode: SqliteCorrupt or SqliteCantOpen or SqliteNotADatabase } => true,
            RepositoryException => true,
            _ => false,
        };

    /// <summary>
    /// ファイルがあれば改名する。
    /// </summary>
    /// <remarks>
    /// <c>File.Exists</c> で分岐しないのは、Data 層が存在確認の API を一切呼ばないことを
    /// <c>DataIsolationTests</c> がアセンブリのメタデータで検証しているため。
    /// 要件の禁止事項（存在確認は「開く」対象 1 件のみ）を機械的に守り続けるための制約。
    /// </remarks>
    private static void MoveIfExists(string from, string to)
    {
        try
        {
            File.Move(from, to, overwrite: true);
        }
        catch (FileNotFoundException)
        {
            // 元ファイルが無ければ退避するものが無い。
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private static void DeleteIfExists(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (FileNotFoundException)
        {
            // 消えていれば目的は果たされている。
        }
        catch (DirectoryNotFoundException)
        {
        }
    }
}
