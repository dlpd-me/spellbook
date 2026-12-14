namespace Spellbook.Data;

/// <summary>
/// Data 層が投げる例外。SQLite 由来の失敗をこの型で包む。
/// </summary>
/// <remarks>
/// 呼び出し側が <c>Microsoft.Data.Sqlite</c> に依存しなくて済むようにする。
/// ログには <c>SqliteErrorCode</c> を併記する。
/// </remarks>
public sealed class RepositoryException : Exception
{
    public RepositoryException(string message)
        : base(message)
    {
    }

    public RepositoryException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public RepositoryException(string message, Exception innerException, int sqliteErrorCode)
        : base(message, innerException)
    {
        SqliteErrorCode = sqliteErrorCode;
    }

    /// <summary>SQLite のエラーコード。分からない場合は <c>null</c>。</summary>
    public int? SqliteErrorCode { get; }
}
