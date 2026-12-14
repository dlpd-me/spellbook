using System.Text;
using Spellbook.Core.ShellLinks;
using Xunit;

namespace Spellbook.Core.Tests.ShellLinks;

/// <summary><c>.lnk</c> 解析手順に対する単体テスト。</summary>
public sealed class ShellLinkReaderTests
{
    private static ShellLinkData ReadOk(ShellLinkBinaryBuilder builder, Encoding? ansi = null)
    {
        var result = ansi is null
            ? ShellLinkReader.Read(builder.Build())
            : ShellLinkReader.Read(builder.Build(), ansi);

        Assert.True(result.IsSuccess, $"解析に失敗した: {result.Error}");
        return result.Data;
    }

    [Fact]
    public void LocalPath_IsReadFromLinkInfo()
    {
        var data = ReadOk(new ShellLinkBinaryBuilder
        {
            LocalBasePath = @"C:\Users\taro\Documents\議事録.docx",
            TargetIdListSize = 32,
        });

        Assert.Equal(@"C:\Users\taro\Documents\議事録.docx", data.TargetPath);
        Assert.False(data.IsDirectory);
    }

    [Fact]
    public void LocalPath_IsJoinedWithCommonPathSuffix()
    {
        var data = ReadOk(new ShellLinkBinaryBuilder
        {
            LocalBasePath = @"C:\Users\taro\",
            CommonPathSuffix = @"Documents\報告.xlsx",
        });

        Assert.Equal(@"C:\Users\taro\Documents\報告.xlsx", data.TargetPath);
    }

    [Fact]
    public void LocalPath_InsertsSeparatorWhenMissing()
    {
        var data = ReadOk(new ShellLinkBinaryBuilder
        {
            LocalBasePath = @"C:\Users\taro",
            CommonPathSuffix = "memo.txt",
        });

        Assert.Equal(@"C:\Users\taro\memo.txt", data.TargetPath);
    }

    [Fact]
    public void UncPath_IsBuiltFromNetName()
    {
        var data = ReadOk(new ShellLinkBinaryBuilder
        {
            NetName = @"\\fileserver\keiri",
            CommonPathSuffix = @"2026\予算.xlsx",
        });

        Assert.Equal(@"\\fileserver\keiri\2026\予算.xlsx", data.TargetPath);
    }

    [Fact]
    public void UncPath_WithoutUnicodeOffsets()
    {
        var data = ReadOk(new ShellLinkBinaryBuilder
        {
            NetName = @"\\server\share",
            CommonPathSuffix = "readme.txt",
            LinkInfoUnicodeOffsets = false,
        });

        Assert.Equal(@"\\server\share\readme.txt", data.TargetPath);
    }

    [Fact]
    public void Folder_IsDetectedFromFileAttributes()
    {
        var data = ReadOk(new ShellLinkBinaryBuilder
        {
            LocalBasePath = @"C:\Users\taro\Documents\会議",
            IsDirectory = true,
        });

        Assert.True(data.IsDirectory);
        Assert.Equal(ShellLinkBinaryBuilder.FileAttributeDirectory, data.FileAttributes);
    }

    [Fact]
    public void IconLocation_IsReadWhenPresent()
    {
        var data = ReadOk(new ShellLinkBinaryBuilder
        {
            LocalBasePath = @"C:\app\tool.exe",
            IconLocation = @"C:\app\icons.dll",
            IconIndex = 3,
        });

        Assert.Equal(@"C:\app\icons.dll", data.IconLocation);
        Assert.Equal(3, data.IconIndex);
    }

    [Fact]
    public void StringData_IsConsumedInFlagOrder()
    {
        // 5 つすべてが並ぶ場合。順序を取り違えると値が入れ替わる。
        var data = ReadOk(new ShellLinkBinaryBuilder
        {
            LocalBasePath = @"C:\app\tool.exe",
            Name = "説明コメント",
            RelativePath = @"..\app\tool.exe",
            WorkingDirectory = @"C:\work",
            Arguments = "--flag value",
            IconLocation = @"C:\app\icons.dll",
        });

        Assert.Equal("説明コメント", data.Name);
        Assert.Equal(@"..\app\tool.exe", data.RelativePath);
        Assert.Equal(@"C:\work", data.WorkingDirectory);
        Assert.Equal("--flag value", data.Arguments);
        Assert.Equal(@"C:\app\icons.dll", data.IconLocation);
    }

    [Fact]
    public void StringData_PartiallyAbsent_DoesNotShiftFollowingFields()
    {
        // NAME_STRING と WORKING_DIR を持たない。存在するものだけが順番に並ぶ。
        var data = ReadOk(new ShellLinkBinaryBuilder
        {
            LocalBasePath = @"C:\app\tool.exe",
            RelativePath = @"..\app\tool.exe",
            Arguments = "--only-arguments",
        });

        Assert.Equal(string.Empty, data.Name);
        Assert.Equal(@"..\app\tool.exe", data.RelativePath);
        Assert.Equal(string.Empty, data.WorkingDirectory);
        Assert.Equal("--only-arguments", data.Arguments);
        Assert.Equal(string.Empty, data.IconLocation);
    }

    [Fact]
    public void Ansi_StringsAreDecodedWithSuppliedEncoding()
    {
        var shiftJis = CreateShiftJis();

        var data = ReadOk(
            new ShellLinkBinaryBuilder
            {
                Unicode = false,
                AnsiEncoding = shiftJis,
                LinkInfoUnicodeOffsets = false,
                LocalBasePath = @"C:\データ\報告書.txt",
                Name = "コメント",
            },
            shiftJis);

        Assert.Equal(@"C:\データ\報告書.txt", data.TargetPath);
        Assert.Equal("コメント", data.Name);
    }

    [Fact]
    public void HotKey_IsKeptAsRawValue()
    {
        // 上位 8 bit が修飾キー（CONTROL=0x02, ALT=0x04）、下位 8 bit が仮想キーコード（'A'=0x41）。
        const ushort ctrlAltA = 0x0641;

        var data = ReadOk(new ShellLinkBinaryBuilder
        {
            LocalBasePath = @"C:\app\tool.exe",
            HotKey = ctrlAltA,
        });

        Assert.Equal(ctrlAltA, data.HotKey);
    }

    [Fact]
    public void HotKey_DefaultsToZero() =>
        Assert.Equal(0, ReadOk(new ShellLinkBinaryBuilder { LocalBasePath = @"C:\a.txt" }).HotKey);

    [Fact]
    public void HeaderTimestamps_AreConvertedToLocalTime()
    {
        var utc = new DateTime(2026, 8, 9, 4, 12, 33, 120, DateTimeKind.Utc);

        var data = ReadOk(new ShellLinkBinaryBuilder
        {
            LocalBasePath = @"C:\a.txt",
            CreationTime = (ulong)utc.ToFileTimeUtc(),
            WriteTime = (ulong)utc.AddHours(1).ToFileTimeUtc(),
            AccessTime = (ulong)utc.AddHours(2).ToFileTimeUtc(),
        });

        Assert.Equal(new DateTimeOffset(utc).ToLocalTime(), data.CreationTime);
        Assert.Equal(new DateTimeOffset(utc.AddHours(1)).ToLocalTime(), data.WriteTime);
        Assert.Equal(new DateTimeOffset(utc.AddHours(2)).ToLocalTime(), data.AccessTime);
    }

    [Fact]
    public void HeaderTimestamps_ZeroBecomesNull()
    {
        // 存在しない値を捏造しない。
        var data = ReadOk(new ShellLinkBinaryBuilder { LocalBasePath = @"C:\a.txt" });

        Assert.Null(data.CreationTime);
        Assert.Null(data.WriteTime);
        Assert.Null(data.AccessTime);
    }

    [Fact]
    public void InvalidHeaderSize_IsRejected()
    {
        var result = ShellLinkReader.Read(
            new ShellLinkBinaryBuilder { LocalBasePath = @"C:\a.txt", OverrideHeaderSize = 0x50 }.Build());

        Assert.Equal(ShellLinkReadError.InvalidSignature, result.Error);
    }

    [Fact]
    public void InvalidClsid_IsRejected()
    {
        var result = ShellLinkReader.Read(
            new ShellLinkBinaryBuilder { LocalBasePath = @"C:\a.txt", CorruptClsid = true }.Build());

        Assert.Equal(ShellLinkReadError.InvalidSignature, result.Error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(75)]
    public void TooShort_IsTruncated(int length) =>
        Assert.Equal(ShellLinkReadError.Truncated, ShellLinkReader.Read(new byte[length]).Error);

    [Fact]
    public void CutInTheMiddle_IsTruncated()
    {
        var full = new ShellLinkBinaryBuilder
        {
            LocalBasePath = @"C:\Users\taro\Documents\議事録.docx",
            Name = "コメント",
            IconLocation = @"C:\app\icons.dll",
        }.Build();

        // ヘッダは通るが LinkInfo / StringData の途中で終わる長さをひととおり試す。
        for (var length = 78; length < full.Length; length += 3)
        {
            var result = ShellLinkReader.Read(full.AsSpan(0, length));

            Assert.False(result.IsSuccess, $"length={length} で成功してしまった");
            Assert.Equal(ShellLinkReadError.Truncated, result.Error);
        }
    }

    [Fact]
    public void NoLinkInfo_IsNoTargetPath()
    {
        // LinkInfo を持たない .lnk（LinkTargetIDList だけで対象を表す形）は読み取り不可として扱う。
        var result = ShellLinkReader.Read(new ShellLinkBinaryBuilder { TargetIdListSize = 16 }.Build());

        Assert.Equal(ShellLinkReadError.NoTargetPath, result.Error);
    }

    [Fact]
    public void Read_IsDeterministic()
    {
        var builder = new ShellLinkBinaryBuilder { LocalBasePath = @"C:\a\b.txt", Name = "x" };

        Assert.Equal(builder.Build(), builder.Build());
    }

    private static Encoding CreateShiftJis()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932);
    }
}
