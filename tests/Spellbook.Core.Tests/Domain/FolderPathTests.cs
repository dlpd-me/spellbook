using Spellbook.Core.Folders;
using Xunit;

namespace Spellbook.Core.Tests.Domain;

/// <summary>
/// フォルダパネルがたどる範囲。
/// </summary>
public sealed class FolderPathTests
{
    [Theory]
    [InlineData(@"C:\work\doc\a.txt", @"C:\work\doc")]
    [InlineData(@"C:\work\doc", @"C:\work")]
    [InlineData(@"C:\work", @"C:\")]
    [InlineData(@"C:\work\", @"C:\")]
    public void GetParent_WalksUpOneLevel(string path, string expected) =>
        Assert.Equal(expected, FolderPath.GetParent(path));

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:")]
    public void GetParent_StopsAtTheDriveRoot(string path) =>
        Assert.Null(FolderPath.GetParent(path));

    [Theory]
    [InlineData(@"\\server\share")]
    [InlineData(@"\\server\share\")]
    [InlineData(@"\\server")]
    public void GetParent_StopsAtTheUncShareRoot(string path)
    {
        // **`TextNormalizer.GetParentPath` との違いはここ。**あちらは `\\server\` を返す。
        // そこはフォルダではないので、パネルが入ると必ず失敗する。
        Assert.Null(FolderPath.GetParent(path));
    }

    [Fact]
    public void GetParent_WalksUpInsideAShare() =>
        Assert.Equal(@"\\server\share\2026", FolderPath.GetParent(@"\\server\share\2026\予算"));

    [Fact]
    public void GetParent_StopsWhenTheNextStepWouldBeTheShareRoot() =>
        Assert.Equal(@"\\server\share", FolderPath.GetParent(@"\\server\share\2026"));

    [Theory]
    [InlineData(@"C:\", true)]
    [InlineData(@"C:\work", false)]
    [InlineData(@"\\server\share", true)]
    [InlineData(@"\\server\share\a", false)]
    public void IsRoot_MatchesGetParent(string path, bool expected)
    {
        Assert.Equal(expected, FolderPath.IsRoot(path));
        Assert.Equal(expected, FolderPath.GetParent(path) is null);
    }

    [Theory]
    [InlineData(@"C:\work\doc\", @"C:\work\doc")]
    [InlineData(@"C:\work\doc", @"C:\work\doc")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:", @"C:\")]
    [InlineData(@"\\server\share\", @"\\server\share")]
    public void Normalize_DropsTheTrailingSeparatorExceptAtTheDriveRoot(string path, string expected) =>
        Assert.Equal(expected, FolderPath.Normalize(path));

    [Theory]
    [InlineData(@"C:\work", "a.txt", @"C:\work\a.txt")]
    [InlineData(@"C:\", "a.txt", @"C:\a.txt")]
    [InlineData(@"\\server\share\", "a.txt", @"\\server\share\a.txt")]
    public void Combine_DoesNotDoubleTheSeparator(string parent, string name, string expected) =>
        Assert.Equal(expected, FolderPath.Combine(parent, name));
}
