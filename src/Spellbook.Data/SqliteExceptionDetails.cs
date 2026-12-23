using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Spellbook.Data;

/// <summary>
/// ログに併記する SQLite の例外の補足を作る。
/// </summary>
/// <remarks>
/// ファイルログ（Platform）は SQLite のパッケージを参照しないので、ここで型を見て文字列にして渡す。
/// 以前はログ側が反射で <c>SqliteErrorCode</c> を読んでいたが、Native AOT のトリミングで発行が止まる。
/// </remarks>
public static class SqliteExceptionDetails
{
    /// <summary><c>SqliteException</c> なら <c>SqliteErrorCode=n</c>。それ以外は <c>null</c>。</summary>
    public static string? Describe(Exception exception) =>
        exception is SqliteException sqlite
            ? string.Create(CultureInfo.InvariantCulture, $"SqliteErrorCode={sqlite.SqliteErrorCode}")
            : null;
}
