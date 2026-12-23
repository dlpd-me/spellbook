using Spellbook.Core.Domain;
using Spellbook.Core.Folders;
using Spellbook.Platform.Windows.Folders;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>
/// フォルダパネルの並べ替え。
/// </summary>
/// <remarks>
/// <para>
/// **ファイルシステムには触れない。**列挙済みの配列を入力に取る。Core から移したのは
/// <c>StrCmpLogicalW</c> に依存するため。
/// </para>
/// <para>
/// **見るのは環境に依らず成立する性質だけ。**`StrCmpLogicalW` はエクスプローラーと同じ
/// 関数なので同じ環境なら並びも一致するが、かなや記号の細かい順序まで環境をまたいで
/// 同じとは限らない。細かい順序までは、ここでは確かめない。
/// </para>
/// </remarks>
public sealed class FolderEntrySorterTests
{
    private static readonly DateTimeOffset Modified =
        new(2026, 8, 29, 10, 0, 0, TimeSpan.FromHours(9));

    private static FolderEntry File(string name) =>
        FolderEntry.Create($@"C:\work\{name}", TargetKind.File, Modified);

    private static FolderEntry Folder(string name) =>
        FolderEntry.Create($@"C:\work\{name}", TargetKind.Folder, Modified);

    private static string[] Names(IReadOnlyList<FolderEntry> entries) =>
        [.. entries.Select(e => e.Name)];

    // ---- 種別の段（要件。エクスプローラーと同じ）----

    [Fact]
    public void PutsFoldersFirstThenNameAscending()
    {
        var sorted = FolderEntrySorter.Sort(
            [File("b.txt"), Folder("zeta"), File("a.txt"), Folder("alpha")]);

        Assert.Equal(["alpha", "zeta", "a.txt", "b.txt"], Names(sorted));
    }

    [Fact]
    public void KeepsFolderAboveFileWithTheSameName()
    {
        // 名前だけで並べると、種別の境目が崩れる。
        var sorted = FolderEntrySorter.Sort([File("同じ名前"), Folder("同じ名前")]);

        Assert.True(sorted[0].IsFolder);
        Assert.False(sorted[1].IsFolder);
    }

    // ---- 数字の自然順（これがエクスプローラーとの差だった）----

    [Fact]
    public void ComparesDigitsAsNumbers()
    {
        // **序数比較では file10 が file2 より前に来ていた。**
        var sorted = FolderEntrySorter.Sort(
            [File("file10.txt"), File("file2.txt"), File("file1.txt")]);

        Assert.Equal(["file1.txt", "file2.txt", "file10.txt"], Names(sorted));
    }

    [Fact]
    public void ComparesDigitsAsNumbersForFoldersToo()
    {
        var sorted = FolderEntrySorter.Sort(
            [Folder("第10章"), Folder("第2章"), Folder("第1章")]);

        Assert.Equal(["第1章", "第2章", "第10章"], Names(sorted));
    }

    [Fact]
    public void IgnoresLeadingZeros()
    {
        // 数値として比べるので、桁を揃えた名前と揃えていない名前が混ざっても並ぶ。
        var sorted = FolderEntrySorter.Sort(
            [File("v10"), File("v002"), File("v1")]);

        Assert.Equal(["v1", "v002", "v10"], Names(sorted));
    }

    // ---- 同点の確定 ----

    [Fact]
    public void IsStableForEntriesThatCompareEqual()
    {
        // 正規化で同じキーになる（全角・半角）。列挙が返した順に依存させない。
        var sorted = FolderEntrySorter.Sort([File("ＡＢＣ.txt"), File("abc.txt")]);

        Assert.Equal(["abc.txt", "ＡＢＣ.txt"], Names(sorted));
    }

    [Fact]
    public void DoesNotModifyTheInput()
    {
        var entries = new[] { File("b.txt"), File("a.txt") };

        FolderEntrySorter.Sort(entries);

        Assert.Equal(["b.txt", "a.txt"], Names(entries));
    }

    [Fact]
    public void AcceptsAnEmptyLevel() =>
        Assert.Empty(FolderEntrySorter.Sort([]));
}
