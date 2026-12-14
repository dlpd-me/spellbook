using Spellbook.Core.Domain;
using Spellbook.Core.Folders;
using Xunit;

namespace Spellbook.Core.Tests.Domain;

/// <summary>
/// フォルダの一覧。
/// </summary>
/// <remarks>
/// **ファイルシステムには触れない。**列挙済みの配列を入力に取る。
/// </remarks>
public sealed class FolderListingTests
{
    private static readonly DateTimeOffset Modified =
        new(2026, 8, 20, 10, 0, 0, TimeSpan.FromHours(9));

    private static FolderEntry File(string name, bool hidden = false) =>
        FolderEntry.Create($@"C:\work\{name}", TargetKind.File, Modified, hidden);

    private static FolderEntry Folder(string name, bool hidden = false) =>
        FolderEntry.Create($@"C:\work\{name}", TargetKind.Folder, Modified, hidden);

    // 並べ替えは `Spellbook.Platform.Windows` へ移した。
    // エクスプローラーと同じ規則にするため `StrCmpLogicalW` に依存し、Core では行えない。
    // このテストも `FolderEntrySorterTests` へ移してある。

    // ---- 絞り込み----

    [Fact]
    public void Filter_MatchesAcrossTheWholeLevel_NotOnlyLoadedRows()
    {
        // **これが壊れると、件数の多いフォルダで絞り込みが黙って効かなくなる。**
        // 表示は 15 件だが、300 件目だけが一致する。
        var entries = Enumerable.Range(1, 300).Select(i => File($"file{i:000}.txt")).ToList();
        entries.Add(File("さがしもの.txt"));

        var listing = new FolderListing(entries);
        Assert.Equal(FolderListing.FirstPageSize, listing.Visible.Count);

        Assert.True(listing.SetFilter("さがしもの"));
        Assert.Equal(1, listing.MatchedCount);
        Assert.Equal("さがしもの.txt", Assert.Single(listing.Visible).Name);
    }

    [Fact]
    public void Filter_IgnoresCase()
    {
        var listing = new FolderListing([File("README.md"), File("other.txt")]);

        listing.SetFilter("readme");

        Assert.Equal("README.md", Assert.Single(listing.Visible).Name);
    }

    [Fact]
    public void Filter_ResetsThePageSize()
    {
        var listing = new FolderListing([.. Enumerable.Range(1, 100).Select(i => File($"a{i:000}.txt"))]);
        listing.LoadMore();
        Assert.Equal(FolderListing.FirstPageSize + FolderListing.NextPageSize, listing.Visible.Count);

        listing.SetFilter("a");

        Assert.Equal(FolderListing.FirstPageSize, listing.Visible.Count);
    }

    [Fact]
    public void Filter_DoesNotInterpretWildcards()
    {
        // 表示名の部分一致だけ。コマンドもワイルドカードも除外も解釈しない（要件）。
        var listing = new FolderListing([File("a1.txt"), File("a*.txt")]);

        listing.SetFilter("a*");

        Assert.Equal("a*.txt", Assert.Single(listing.Visible).Name);
    }

    // ---- 追加読み込み ----

    [Fact]
    public void LoadMore_AddsOnePageAndStopsAtTheEnd()
    {
        var listing = new FolderListing([.. Enumerable.Range(1, 20).Select(i => File($"a{i:000}.txt"))]);

        Assert.Equal(FolderListing.FirstPageSize, listing.Visible.Count);
        Assert.True(listing.HasMore);

        Assert.True(listing.LoadMore());
        Assert.Equal(20, listing.Visible.Count);
        Assert.False(listing.HasMore);
        Assert.False(listing.LoadMore());
    }

    // ---- 目的の項目まで伸ばす----

    [Fact]
    public void EnsureVisible_ExtendsThePageUntilTheItemIsShown()
    {
        // 親へ上がったときに元いたフォルダを選ぶ。**16 件目以降にいることがある。**
        var listing = new FolderListing([.. Enumerable.Range(1, 100).Select(i => Folder($"f{i:000}"))]);

        Assert.Equal(FolderListing.FirstPageSize, listing.Visible.Count);

        Assert.True(listing.EnsureVisible(@"C:\work\f050"));

        Assert.Contains(listing.Visible, e => e.Name == "f050");
    }

    [Fact]
    public void EnsureVisible_KeepsThePageBoundary()
    {
        var listing = new FolderListing([.. Enumerable.Range(1, 100).Select(i => Folder($"f{i:000}"))]);

        listing.EnsureVisible(@"C:\work\f017");

        // 半端な件数で止めると、続きの読み込みが 1 回ずれる。
        Assert.Equal(FolderListing.FirstPageSize + FolderListing.NextPageSize, listing.Visible.Count);
    }

    [Fact]
    public void EnsureVisible_DoesNotShrinkTheCurrentPage()
    {
        var listing = new FolderListing([.. Enumerable.Range(1, 100).Select(i => Folder($"f{i:000}"))]);
        listing.LoadMore();
        var before = listing.Visible.Count;

        Assert.True(listing.EnsureVisible(@"C:\work\f001"));

        Assert.Equal(before, listing.Visible.Count);
    }

    [Fact]
    public void EnsureVisible_ReturnsFalseWhenTheItemIsFilteredOut()
    {
        var listing = new FolderListing([Folder("見つかる"), Folder("隠れる", hidden: true)]);

        // 隠し指定で外れている。選びようがないので先頭のままにする。
        Assert.False(listing.EnsureVisible(@"C:\work\隠れる"));
        Assert.False(listing.EnsureVisible(@"C:\work\存在しない"));
    }

    // ---- 隠し項目----

    [Fact]
    public void HiddenItems_AreExcludedByDefault()
    {
        var listing = new FolderListing([File("visible.txt"), File("desktop.ini", hidden: true)]);

        Assert.Equal("visible.txt", Assert.Single(listing.Visible).Name);
        Assert.Equal(1, listing.VisibleCount);
    }

    [Fact]
    public void HiddenItems_AppearWhenTheSettingIsOn()
    {
        var listing = new FolderListing([File("visible.txt"), File("desktop.ini", hidden: true)], showHiddenItems: true);

        Assert.Equal(2, listing.Visible.Count);
        Assert.Equal(2, listing.VisibleCount);
    }

    [Fact]
    public void HiddenItems_ToggleReusesTheSameArray()
    {
        // **切り替えで再列挙しない**。同じインスタンスの上で出し分けるだけ。
        var listing = new FolderListing([File("visible.txt"), File("desktop.ini", hidden: true)]);

        Assert.True(listing.SetShowHiddenItems(true));
        Assert.Equal(2, listing.Visible.Count);

        Assert.True(listing.SetShowHiddenItems(false));
        Assert.Single(listing.Visible);

        Assert.False(listing.SetShowHiddenItems(false));
    }

    [Fact]
    public void HiddenItems_StayExcludedFromTheFilter()
    {
        // 絞り込みには両方が当たるが、隠し項目は先に外れている。
        var listing = new FolderListing([File("secret.txt", hidden: true), File("target.txt")]);

        listing.SetFilter("t.txt");

        Assert.Equal("target.txt", Assert.Single(listing.Visible).Name);
    }

    // ---- 属性----

    [Fact]
    public void Entry_KeepsTheSizeForFilesOnly()
    {
        // フォルダの大きさは配下の再帰列挙になり、1 階層 1 回を破る。
        var file = FolderEntry.Create(@"C:\work\a.txt", TargetKind.File, Modified, sizeBytes: 1234);
        var folder = FolderEntry.Create(@"C:\work\sub", TargetKind.Folder, Modified, sizeBytes: 1234);

        Assert.Equal(1234, file.SizeBytes);
        Assert.Null(folder.SizeBytes);
    }

    [Fact]
    public void Entry_KeepsZeroApartFromMissing()
    {
        // 空のファイル（0 バイト）と、フォルダの「欄が無い」は別の意味。
        var empty = FolderEntry.Create(@"C:\work\empty.txt", TargetKind.File, Modified, sizeBytes: 0);

        Assert.Equal(0, empty.SizeBytes);
    }

    [Fact]
    public void Entry_TreatsHiddenAndSystemTheSame()
    {
        // 画面での扱いが同じなので、2 つを分けて持たない。
        var hidden = FolderEntry.Create(@"C:\work\a", TargetKind.File, Modified, isHidden: true);

        Assert.True(hidden.IsHidden);
        Assert.Equal("a", hidden.Name);
        Assert.Equal(Modified, hidden.ModifiedAt);
    }
}
