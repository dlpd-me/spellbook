using Spellbook.Core.Csv;
using Spellbook.Core.Domain;
using Xunit;

namespace Spellbook.Core.Tests.Csv;

/// <summary>お気に入りの CSV（要件「お気に入り」の管理画面）。</summary>
public sealed class FavoriteCsvTests
{
    private static FavoriteEntry Fav(
        string name,
        string path = @"C:\work\a.txt",
        TargetKind kind = TargetKind.File,
        params string[] tags) =>
        FavoriteEntry.Create(name, path, kind, tags);

    private static List<FavoriteEntry> ReadOk(string text)
    {
        Assert.True(FavoriteCsv.TryRead(text, out var entries, out var error), error?.Detail);
        return entries;
    }

    // ---- 書き出し ----

    [Fact]
    public void Write_StartsWithTheHeader()
    {
        var text = FavoriteCsv.Write([]);

        Assert.StartsWith("display_name,target_path,target_kind,tags", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_RoundTrips()
    {
        var entries = new List<FavoriteEntry>
        {
            Fav("今期の予算", @"C:\work\経理\2026.xlsx", TargetKind.File, "経理", "2026"),
            Fav("作業フォルダ", @"C:\work", TargetKind.Folder),
        };

        var read = ReadOk(FavoriteCsv.Write(entries));

        Assert.Equal(["今期の予算", "作業フォルダ"], read.Select(e => e.DisplayName));
        Assert.Equal(["経理", "2026"], read[0].Tags);
        Assert.True(read[1].IsFolder);
    }

    [Fact]
    public void Write_QuotesFieldsWithCommas()
    {
        var read = ReadOk(FavoriteCsv.Write([Fav("予算, 確定版")]));

        Assert.Equal("予算, 確定版", Assert.Single(read).DisplayName);
    }

    // ---- 読み込み ----

    [Fact]
    public void Read_UsesTheHeaderNotTheColumnOrder()
    {
        // 手で並べ替えられても読めること。
        var read = ReadOk("target_path,display_name\r\nC:\\a.txt,資料\r\n");

        var entry = Assert.Single(read);
        Assert.Equal("資料", entry.DisplayName);
        Assert.Equal(@"C:\a.txt", entry.TargetPath);
    }

    [Fact]
    public void Read_TreatsAMissingKindAsFile()
    {
        // **手で書いた CSV で省かれやすい。**弾くと使いにくい。
        var read = ReadOk("display_name,target_path\r\n資料,C:\\a.txt\r\n");

        Assert.Equal(TargetKind.File, Assert.Single(read).TargetKind);
    }

    [Fact]
    public void Read_AssignsTheOrderFromTheRowOrder()
    {
        var read = ReadOk("display_name,target_path\r\nA,C:\\a\r\nB,C:\\b\r\nC,C:\\c\r\n");

        Assert.Equal([0, 1, 2], read.Select(e => e.SortOrder));
    }

    [Fact]
    public void Read_SplitsTagsBySemicolon()
    {
        var read = ReadOk("display_name,target_path,tags\r\n資料,C:\\a,経理;2026\r\n");

        Assert.Equal(["経理", "2026"], Assert.Single(read).Tags);
    }

    [Fact]
    public void Read_SkipsATrailingBlankLine()
    {
        var read = ReadOk("display_name,target_path\r\nA,C:\\a\r\n\r\n");

        Assert.Single(read);
    }

    [Fact]
    public void Read_DoesNotCheckTheTarget()
    {
        // **登録時に対象の存在を確かめない**（要件）。
        var read = ReadOk("display_name,target_path\r\nまだ無い,Z:\\future\\plan.xlsx\r\n");

        Assert.Single(read);
    }

    // ---- 失敗 ----

    [Fact]
    public void Read_RejectsAMissingRequiredColumn()
    {
        Assert.False(FavoriteCsv.TryRead("target_path\r\nC:\\a.txt\r\n", out var entries, out var error));

        Assert.Empty(entries);
        Assert.Equal(CsvValidationErrorKind.MissingRequiredColumn, error?.Kind);
    }

    [Fact]
    public void Read_RejectsAnEmptyDisplayName()
    {
        Assert.False(FavoriteCsv.TryRead("display_name,target_path\r\n,C:\\a\r\n", out _, out var error));

        Assert.Equal(CsvValidationErrorKind.MissingRequiredValue, error?.Kind);
        Assert.Equal(2, error?.LineNumber);
    }

    [Fact]
    public void Read_RejectsAnUnknownKind()
    {
        Assert.False(FavoriteCsv.TryRead(
            "display_name,target_path,target_kind\r\nA,C:\\a,drive\r\n", out _, out var error));

        Assert.Equal(CsvValidationErrorKind.InvalidEnumValue, error?.Kind);
    }

    [Fact]
    public void Read_ReturnsNothingWhenOneRowFails()
    {
        // **1 件でも失敗したら何も返さない**（要件）。途中まで取り込んだ状態を残さない。
        Assert.False(FavoriteCsv.TryRead(
            "display_name,target_path\r\nA,C:\\a\r\n,C:\\b\r\nC,C:\\c\r\n", out var entries, out _));

        Assert.Empty(entries);
    }

    [Fact]
    public void Read_RejectsAnEmptyDocument()
    {
        Assert.False(FavoriteCsv.TryRead(string.Empty, out var entries, out _));

        Assert.Empty(entries);
    }
}
