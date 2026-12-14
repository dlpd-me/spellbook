using Xunit;

namespace Spellbook.Core.Tests;

/// <summary>
/// プレースホルダ。このプロジェクトのテストが入ったら削除する。
/// </summary>
public sealed class ProjectLayoutTests
{
    [Fact]
    public void CoreAssemblyIsLoadable()
    {
        var assembly = typeof(Spellbook.Core.CoreAssemblyMarker).Assembly;
        Assert.Equal("Spellbook.Core", assembly.GetName().Name);
    }
}
