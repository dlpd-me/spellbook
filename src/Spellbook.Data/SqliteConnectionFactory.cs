using Microsoft.Data.Sqlite;

namespace Spellbook.Data;

/// <summary>
/// DB コネクションの生成と起動時 PRAGMA の適用。
/// </summary>
/// <remarks>
/// <para>
/// **接続文字列に <c>Cache=Shared</c> を付けない。** 共有キャッシュはテーブルレベルのロックになり、
/// WAL による読み書きの同時実行が効かなくなる。省略すると既定の private になる。
/// </para>
/// <para>
/// 読み取り（検索）と書き込み（同期）は別のコネクションで行う。
/// 書き込み側は <see cref="WriteQueue"/> が 1 本だけ保持する。
/// </para>
/// </remarks>
public sealed class SqliteConnectionFactory
{
    /// <summary><c>busy_timeout</c> のミリ秒。</summary>
    public const int BusyTimeoutMilliseconds = 5000;

    public SqliteConnectionFactory(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        DatabasePath = databasePath;
        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,

            // Cache は指定しない。既定の private のままにする。

            // プーリングを切る。プールに残ったコネクションは閉じた後もファイルを掴み続けるため、
            // 破損時の退避で改名できなくなる。
            // 掴みを外す SqliteConnection.ClearAllPools() はプロセス全体に効き、
            // 別の用途で使用中のコネクションまで巻き込むので使わない。
            // 書き込み側は WriteQueue が 1 本を持ち続けるため、開き直しの費用は検索だけにかかる。
            Pooling = false,
        }.ToString();
    }

    public string DatabasePath { get; }

    public string ConnectionString { get; }

    /// <summary>コネクションを開き、起動時 PRAGMA を適用して返す。</summary>
    public SqliteConnection CreateAndOpen()
    {
        var connection = new SqliteConnection(ConnectionString);
        try
        {
            connection.Open();
            ApplyStartupPragmas(connection);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>起動時の PRAGMA を適用する。</summary>
    public static void ApplyStartupPragmas(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        // journal_mode は DB ファイル側に残る設定だが、開くたびに指定しても害はない。
        Execute(connection, "PRAGMA journal_mode=WAL;");

        // 以下はコネクション単位の設定のため、開くたびに必要。
        Execute(connection, "PRAGMA synchronous=NORMAL;");
        Execute(connection, $"PRAGMA busy_timeout={BusyTimeoutMilliseconds};");

        // 現在のスキーマに外部キーは 1 つもないため効果はない。
        // 将来テーブルを増やしたときに有効な状態から始められるよう残している。
        Execute(connection, "PRAGMA foreign_keys=ON;");
    }

    /// <summary><c>PRAGMA quick_check</c> の結果を返す。<c>ok</c> 以外は破損とみなす。</summary>
    public static bool QuickCheck(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check;";
        var result = command.ExecuteScalar() as string;

        return string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase);
    }

    internal static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
