using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>
/// プレースホルダ。このプロジェクトのテストが入ったら削除する。
/// </summary>
public sealed class ProjectLayoutTests
{
    [Fact]
    public void RunsOnWindows()
    {
        Assert.True(OperatingSystem.IsWindows());
    }
}
