using Spellbook.Core.Domain;
using Spellbook.Platform.Windows.Shell;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>詳細パネルの表示書式。</summary>
public sealed class DetailPresentationTests
{
    [Fact]
    public void Existence_ShowsCheckingUntilTheResultArrives()
    {
        // パネルは確認を待たずに出す。返るまでの表示が要る。
        Assert.Equal("確認中…", DetailPresentation.ExistenceText(null));
    }

    [Theory]
    [InlineData(ExistenceResult.Exists, "あり")]
    [InlineData(ExistenceResult.Missing, "見つかりません")]
    [InlineData(ExistenceResult.Inaccessible, "アクセスできません")]
    public void Existence_IsShownPerResult(ExistenceResult result, string expected) =>
        Assert.Equal(expected, DetailPresentation.ExistenceText(new TargetInspection(result, null)));

    [Fact]
    public void Size_IsOmittedWhenThereIsNone()
    {
        // フォルダと、確認できなかった対象。
        Assert.Null(DetailPresentation.SizeText(null));
        Assert.Null(DetailPresentation.SizeText(new TargetInspection(ExistenceResult.Exists, null)));
    }

    [Fact]
    public void Size_ZeroIsShownNotTreatedAsUnknown()
    {
        // 0 バイトと「サイズ不明」は別物。
        Assert.Equal("0 バイト", DetailPresentation.SizeText(new TargetInspection(ExistenceResult.Exists, 0)));
    }

    [Theory]
    [InlineData(512, "512 バイト")]
    [InlineData(1023, "1023 バイト")]
    [InlineData(1024, "1 KB（1,024 バイト）")]
    [InlineData(49357, "48.2 KB（49,357 バイト）")]
    [InlineData(1048576, "1 MB（1,048,576 バイト）")]
    public void Size_ScalesAboveOneKilobyte(long bytes, string expected) =>
        Assert.Equal(expected, DetailPresentation.SizeText(new TargetInspection(ExistenceResult.Exists, bytes)));

    [Fact]
    public void Kind_ShowsTheExtensionForFiles()
    {
        Assert.Equal("ファイル ・ .docx", DetailPresentation.KindText(Entry(TargetKind.File, "docx")));
        Assert.Equal("ファイル", DetailPresentation.KindText(Entry(TargetKind.File, string.Empty)));
        Assert.Equal("フォルダ", DetailPresentation.KindText(Entry(TargetKind.Folder, string.Empty)));
    }

    [Fact]
    public void HiddenShortcuts_AreSummarisedOnlyWhenSomeAreOmitted()
    {
        // 全件出ているなら余計な行を足さない。
        Assert.Null(DetailPresentation.HiddenShortcutText(Detail(total: 1)));

        var text = DetailPresentation.HiddenShortcutText(Detail(total: 716));

        Assert.NotNull(text);
        Assert.Contains("ほか 715 件", text, StringComparison.Ordinal);
        Assert.Contains("最古", text, StringComparison.Ordinal);
    }

    private static RecentEntry Entry(TargetKind kind, string extension) =>
        new()
        {
            ShortcutCreatedDate = 20260809,
            TargetPathKey = @"c:\a\1.txt",
            TargetPath = @"C:\a\1.txt",
            DisplayName = "1.txt",
            DisplayNameKey = "1.txt",
            TargetKind = kind,
            Extension = extension,
            ShortcutPath = @"C:\Recent\1.txt.lnk",
            ShortcutCreatedAt = Moment,
            ShortcutModifiedAt = Moment,
            LastUsedAt = Moment,
            LastUsedDate = 20260809,
            LastSyncedAt = Moment,
        };

    private static TargetDetail Detail(int total)
    {
        var entry = Entry(TargetKind.File, "txt");

        return new TargetDetail
        {
            Latest = entry,
            RecentShortcuts = [entry],
            TotalShortcutCount = total,
            OldestUsedAt = Moment,
        };
    }

    private static DateTimeOffset Moment { get; } =
        new(2026, 8, 9, 12, 0, 0, TimeSpan.FromHours(9));
}
