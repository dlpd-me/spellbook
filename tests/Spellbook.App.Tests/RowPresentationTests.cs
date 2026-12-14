using Spellbook.Core.Domain;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>一覧 1 行の表示の変換テスト。</summary>
public sealed class RowPresentationTests
{
    private static SearchResultItem Item(string targetPath = @"C:\a\b\memo.txt") =>
        new()
        {
            TargetPathKey = targetPath.ToLowerInvariant(),
            TargetPath = targetPath,
            DisplayName = Core.Text.TextNormalizer.GetDisplayName(targetPath),
            TargetKind = TargetKind.File,
            Extension = "txt",
            IconSourcePath = targetPath,
            LastUsedAt = new DateTimeOffset(2026, 8, 14, 9, 32, 0, TimeSpan.FromHours(9)),
            SourceCount = 1,
        };

    [Theory]
    [InlineData(0, "1")]
    [InlineData(1, "2")]
    [InlineData(4, "5")]
    public void PositionLabel_IsShownForTheFirstFiveRows(int index, string expected) =>
        Assert.Equal(expected, RowPresentation.PositionLabel(index));

    [Fact]
    public void AutomationName_EndsWithThePositionForTheFirstFiveRows()
    {
        // 番号は行末にあるので最後に読ませる（画面の並びに合わせる）。
        var name = RowPresentation.AutomationName(Item(), itemIndex: 2);

        Assert.EndsWith("、3", name, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(9)]
    [InlineData(29)]
    public void PositionLabel_IsEmptyBeyondTheFifthRow(int index)
    {
        // 押せるキーが無い位置に番号を振ると、操作と表示が食い違う。
        Assert.Equal(string.Empty, RowPresentation.PositionLabel(index));
    }

    [Fact]
    public void AutomationName_OmitsThePositionBeyondTheFifthRow()
    {
        // 番号を読み上げないと Alt+1〜5 を画面を見ずに使えない。
        // 6 行目以降は押せるキーが無いので付けない。
        var name = RowPresentation.AutomationName(Item(), itemIndex: 5);

        Assert.StartsWith("memo.txt、", name, StringComparison.Ordinal);
        Assert.DoesNotContain("、6", name, StringComparison.Ordinal);
    }

    [Fact]
    public void AutomationName_KeepsTheOnScreenOrder()
    {
        // 読み上げの順序は画面の並びに合わせる。表示名 → 日時 → パス → 番号。
        var name = RowPresentation.AutomationName(Item(), itemIndex: 0);

        Assert.Equal(@"memo.txt、2026-08-14 09:32、C:\a\b\、1", name);
    }

    // ---- 一覧に出す大きさ----

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1, "1 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(1048576, "1 MB")]
    [InlineData(1073741824, "1 GB")]
    public void CompactSize_ScalesTheUnit(long bytes, string expected) =>
        Assert.Equal(expected, RowPresentation.CompactSize(bytes));

    [Fact]
    public void CompactSize_IsEmptyWhenThereIsNoSize()
    {
        // フォルダと「..」の行。**0 バイトとは区別する。**
        Assert.Equal(string.Empty, RowPresentation.CompactSize(null));
        Assert.NotEqual(string.Empty, RowPresentation.CompactSize(0));
    }

    // ---- 入力欄の左のアイコンのフレーム----

    [Theory]
    [InlineData(1.0, 48)]
    [InlineData(1.25, 60)]
    [InlineData(1.5, 72)]
    [InlineData(1.75, 84)]
    [InlineData(2.0, 96)]
    [InlineData(2.5, 120)]
    [InlineData(1.1, 53)]
    public void PhysicalIconSize_ScalesTheLogicalSize(double scale, int expected) =>
        Assert.Equal(expected, RowPresentation.PhysicalIconSize(48, scale));

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void PhysicalIconSize_FallsBackToOneHundredPercent(double scale)
    {
        // 倍率が取れないときにアイコンを消したり巨大なフレームを選んだりしない。
        Assert.Equal(48, RowPresentation.PhysicalIconSize(48, scale));
    }

    [Theory]
    [InlineData(57, 1.0, 4)]
    [InlineData(58, 1.0, 5)]
    [InlineData(57, 2.0, 4.5)]
    [InlineData(57.6, 1.25, 4.8)]
    [InlineData(40, 1.0, 0)]
    [InlineData(0, 1.0, 0)]
    [InlineData(57, 0, 4)]
    public void CenteredOffset_LandsOnAWholePhysicalPixel(double height, double scale, double expected) =>
        Assert.Equal(expected, RowPresentation.CenteredOffset(height, 48, scale), 3);

    [Theory]
    [InlineData(48, 48)]
    [InlineData(60, 60)]
    [InlineData(72, 72)]
    [InlineData(96, 96)]
    [InlineData(84, 96)]
    [InlineData(120, 256)]
    [InlineData(20, 24)]
    public void SelectPngFrame_PicksTheSmallestFrameThatCoversTheSize(int size, int expected)
    {
        // v19 の `.ico` と同じ並び。一致する寸法があれば縮めずにそれを使う。
        // 以前は倍率にかかわらず 96 を選んでいた。
        var ico = BuildIco(png: [16, 24, 32, 48, 60, 72, 96, 256]);

        Assert.Equal(expected, FrameWidth(RowPresentation.SelectPngFrame(ico, size)));
    }

    [Fact]
    public void SelectPngFrame_UsesTheLargestFrameWhenNoneIsBigEnough()
    {
        var ico = BuildIco(png: [16, 32]);

        Assert.Equal(32, FrameWidth(RowPresentation.SelectPngFrame(ico, 48)));
    }

    [Fact]
    public void SelectPngFrame_IgnoresBitmapFrames()
    {
        // BMP のフレームは BitmapImage へそのまま渡せないので選ばない。
        var ico = BuildIco(png: [32], bmp: [48]);

        Assert.Equal(32, FrameWidth(RowPresentation.SelectPngFrame(ico, 48)));
    }

    [Fact]
    public void SelectPngFrame_IsNullWithoutPngFrames() =>
        Assert.Null(RowPresentation.SelectPngFrame(BuildIco(png: [], bmp: [48]), 48));

    /// <summary>
    /// 寸法だけを持つ `.ico` を組む。各フレームの中身は PNG または BMP の先頭 8 バイトと、
    /// 見分けるための幅（4 バイト）。<c>SelectPngFrame</c> は中身を復号しないのでこれで足りる。
    /// </summary>
    private static byte[] BuildIco(int[] png, int[]? bmp = null)
    {
        byte[] pngSignature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        byte[] bmpHeader = [40, 0, 0, 0, 0, 0, 0, 0];

        var frames = png.Select(w => (Width: w, Head: pngSignature))
            .Concat((bmp ?? []).Select(w => (Width: w, Head: bmpHeader)))
            .ToArray();

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)frames.Length);

        const int FrameSize = 12;
        var offset = 6 + (frames.Length * 16);

        foreach (var (width, _) in frames)
        {
            var side = (byte)(width >= 256 ? 0 : width);
            writer.Write(side);
            writer.Write(side);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write((uint)FrameSize);
            writer.Write((uint)offset);
            offset += FrameSize;
        }

        foreach (var (width, head) in frames)
        {
            writer.Write(head);
            writer.Write(width);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static int FrameWidth(byte[]? frame)
    {
        Assert.NotNull(frame);
        return BitConverter.ToInt32(frame, 8);
    }
}
