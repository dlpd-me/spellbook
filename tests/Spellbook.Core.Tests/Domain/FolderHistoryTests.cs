using Spellbook.Core.Folders;
using Xunit;

namespace Spellbook.Core.Tests.Domain;

/// <summary>
/// フォルダパネルの履歴。
/// </summary>
public sealed class FolderHistoryTests
{
    [Fact]
    public void Push_MovesCurrentToTheNewLocation()
    {
        var history = new FolderHistory();

        Assert.True(history.Push(@"C:\a"));
        Assert.True(history.Push(@"C:\a\b"));

        Assert.Equal(@"C:\a\b", history.Current);
        Assert.True(history.CanGoBack);
        Assert.False(history.CanGoForward);
    }

    [Fact]
    public void Push_IgnoresTheSameLocation()
    {
        // 連続で同じ階層へ入っても積み上がらない。積むと Alt+← が空振りする。
        var history = new FolderHistory();
        history.Push(@"C:\a");

        Assert.False(history.Push(@"C:\a"));
        Assert.False(history.Push(@"C:\A\"));
        Assert.Equal(1, history.Count);
    }

    [Fact]
    public void GoBackAndForward_WalkTheSameChain()
    {
        var history = new FolderHistory();
        history.Push(@"C:\a");
        history.Push(@"C:\a\b");
        history.Push(@"C:\a\b\c");

        Assert.Equal(@"C:\a\b", history.GoBack());
        Assert.Equal(@"C:\a", history.GoBack());
        Assert.Null(history.GoBack());

        Assert.Equal(@"C:\a\b", history.GoForward());
        Assert.Equal(@"C:\a\b\c", history.GoForward());
        Assert.Null(history.GoForward());
    }

    [Fact]
    public void Push_AfterGoingBack_DropsTheForwardEntries()
    {
        // **分岐は持たない**。木にすると「進む」が複数になり、キー 1 つでは選べない。
        var history = new FolderHistory();
        history.Push(@"C:\a");
        history.Push(@"C:\a\b");
        history.GoBack();

        history.Push(@"C:\a\x");

        Assert.False(history.CanGoForward);
        Assert.Equal(@"C:\a\x", history.Current);
        Assert.Equal(@"C:\a", history.GoBack());
    }

    [Fact]
    public void Clear_DropsEverything()
    {
        var history = new FolderHistory();
        history.Push(@"C:\a");
        history.Push(@"C:\a\b");

        history.Clear();

        Assert.Null(history.Current);
        Assert.False(history.CanGoBack);
        Assert.False(history.CanGoForward);
        Assert.Equal(0, history.Count);
    }
}
