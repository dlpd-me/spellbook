using Xunit;

namespace Spellbook.Data.Tests;

/// <summary>
/// プレースホルダ。このプロジェクトのテストが入ったら削除する。
/// </summary>
public sealed class ProjectLayoutTests
{
    [Fact]
    public void SqliteProviderIsAvailable()
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        connection.Open();
        Assert.Equal(System.Data.ConnectionState.Open, connection.State);
    }
}
