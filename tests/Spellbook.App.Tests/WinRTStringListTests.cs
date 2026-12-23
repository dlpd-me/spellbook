using Spellbook.App;
using Spellbook.Core.Domain;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>
/// WinRT へ渡す一覧の実体。
/// </summary>
/// <remarks>
/// テストは JIT で走るので、Native AOT での例外そのものは再現しない。
/// ここでは、公開を明示した型（<c>List&lt;string&gt;</c>）から外れていないことだけを見る。
/// </remarks>
public sealed class WinRTStringListTests
{
    [Fact]
    public void 一件の一覧は公開を明示した型で作る()
    {
        var list = WinRTStringList.Of(".csv");

        Assert.IsType<List<string>>(list);
        Assert.Equal([".csv"], list);
    }

    [Fact]
    public void お気に入りのタグは公開を明示した型へ写す()
    {
        var entry = FavoriteEntry.Create("資料", @"C:\Users\user\Documents", TargetKind.Folder, ["作業", "試験"]);

        var list = WinRTStringList.From(entry.Tags);

        Assert.IsType<List<string>>(list);
        Assert.Equal(entry.Tags, list);
    }
}
