using Microsoft.Data.Sqlite;
using Xunit;

namespace Spellbook.Data.Tests;

/// <summary>ログに併記する SQLite の例外の補足のテスト。</summary>
public sealed class SqliteExceptionDetailsTests
{
    [Fact]
    public void SqliteException_GivesErrorCode()
    {
        var exception = new SqliteException("database is locked", 5);

        Assert.Equal("SqliteErrorCode=5", SqliteExceptionDetails.Describe(exception));
    }

    [Fact]
    public void OtherException_GivesNull()
    {
        Assert.Null(SqliteExceptionDetails.Describe(new InvalidOperationException("x")));
    }
}
