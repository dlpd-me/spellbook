using System.Text;
using Spellbook.Core.ShellLinks;
using Xunit;

namespace Spellbook.Core.Tests.ShellLinks;

/// <summary>
/// **Windows 自身が生成した** <c>.lnk</c> を解析できることを確認する。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ShellLinkReaderTests"/> のフィクスチャは <see cref="ShellLinkBinaryBuilder"/> が
/// 組み立てた合成データで、書き手と読み手の解釈が同じであるため**両方が同じように間違っていても気づけない**。
/// ここでは Windows の <c>IShellLink</c> が書いた実物を第三者の基準として使う。
/// </para>
/// <para>
/// 実物は <c>tests/data/shortcuts/real-*.lnk</c>。生成手順は同ディレクトリの README を参照。
/// 対象パスを <c>C:\SpellbookFixtures\</c> 配下にしてあるため、どの環境で読んでも同じ値になる。
/// </para>
/// </remarks>
public sealed class RealShellLinkTests
{
    /// <summary>実物の Recent フォルダの <c>.lnk</c> が使うコードページ。</summary>
    private static Encoding Ansi
    {
        get
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(932);
        }
    }

    private static ShellLinkData ReadReal(string name)
    {
        var bytes = File.ReadAllBytes(Path.Combine(RepositoryPaths.TestData("shortcuts"), name + ".lnk"));
        var result = ShellLinkReader.Read(bytes, Ansi);

        Assert.True(result.IsSuccess, $"{name}: {result.Error}");
        return result.Data;
    }

    [Theory]
    [InlineData("real-local-file-ascii", @"C:\SpellbookFixtures\Documents\report.txt", false)]
    [InlineData("real-local-file-japanese", @"C:\SpellbookFixtures\Documents\議事録.docx", false)]
    [InlineData("real-local-folder", @"C:\SpellbookFixtures\Documents\会議", true)]
    [InlineData("real-with-metadata", @"C:\SpellbookFixtures\Program\tool.exe", false)]
    public void RealShortcut_IsParsed(string name, string expectedPath, bool expectedIsDirectory)
    {
        var data = ReadReal(name);

        Assert.Equal(expectedPath, data.TargetPath);
        Assert.Equal(expectedIsDirectory, data.IsDirectory);
    }

    [Fact]
    public void RealShortcut_StringDataIsReadInFlagOrder()
    {
        var data = ReadReal("real-with-metadata");

        Assert.Equal("説明コメント", data.Name);
        Assert.Equal(@"C:\SpellbookFixtures\Program", data.WorkingDirectory);
        Assert.Equal("--flag value", data.Arguments);
        Assert.Equal(@"C:\SpellbookFixtures\Program\tool.exe", data.IconLocation);
        Assert.Equal(3, data.IconIndex);
    }

    [Fact]
    public void RealShortcut_UsesAnsiLocalBasePath()
    {
        // 実物の Recent の .lnk は LinkInfoHeaderSize = 0x1C で、Unicode 版オフセットを持たない。
        // 対象パスはシステム既定のコードページで格納される。
        var bytes = File.ReadAllBytes(
            Path.Combine(RepositoryPaths.TestData("shortcuts"), "real-local-file-japanese.lnk"));

        var idListSize = BitConverter.ToUInt16(bytes, 0x4C);
        var linkInfo = 0x4C + 2 + idListSize;

        Assert.Equal(0x1Cu, BitConverter.ToUInt32(bytes, linkInfo + 4));
    }

    [Fact]
    public void WrongAnsiEncoding_CorruptsNonAsciiPath()
    {
        // Platform.Windows が ANSI コードページを注入しなければならない理由。
        // 既定の Latin1 のままだと非 ASCII のパスが壊れる。
        var bytes = File.ReadAllBytes(
            Path.Combine(RepositoryPaths.TestData("shortcuts"), "real-local-file-japanese.lnk"));

        var withLatin1 = ShellLinkReader.Read(bytes);
        var withCp932 = ShellLinkReader.Read(bytes, Ansi);

        Assert.True(withLatin1.IsSuccess);
        Assert.True(withCp932.IsSuccess);
        Assert.NotEqual(withCp932.Data.TargetPath, withLatin1.Data.TargetPath);
        Assert.Equal(@"C:\SpellbookFixtures\Documents\議事録.docx", withCp932.Data.TargetPath);
    }

    [Fact]
    public void AsciiPath_IsEncodingIndependent()
    {
        var bytes = File.ReadAllBytes(
            Path.Combine(RepositoryPaths.TestData("shortcuts"), "real-local-file-ascii.lnk"));

        Assert.Equal(
            ShellLinkReader.Read(bytes, Ansi).Data!.TargetPath,
            ShellLinkReader.Read(bytes).Data!.TargetPath);
    }

    // ---- エクスプローラーが作った .lnk ----
    //
    // 上の real-*.lnk は WScript.Shell（IShellLink）製。こちらはエクスプローラーが
    // 「ショートカットの作成」で作ったもので、Recent フォルダに並ぶものと生成元が同じ。
    // 対象の実体は tests/data/targetfiles/ にある。

    [Theory]
    [InlineData("Excel.xlsx")]
    [InlineData("PowerPoint.pptx")]
    [InlineData("Text.txt")]
    [InlineData("Word.docx")]
    [InlineData("Zip.zip")]
    public void ExplorerShortcut_ResolvesToTargetFile(string targetName)
    {
        var data = ReadReal(targetName);

        // 対象パスの末尾がフィクスチャの配置と一致すること。
        // 先頭は生成した端末の絶対パスなので、末尾の 3 セグメントで判定する。
        Assert.EndsWith(
            Path.Combine("tests", "data", "targetfiles", targetName),
            data.TargetPath,
            StringComparison.OrdinalIgnoreCase);

        // ドライブから始まる絶対パスとして組み立てられていること。
        Assert.Matches(@"^[A-Za-z]:\\", data.TargetPath);
        Assert.False(data.IsDirectory);
    }

    [Fact]
    public void ExplorerShortcut_HasLinkInfoAndRelativePath()
    {
        var bytes = File.ReadAllBytes(Path.Combine(RepositoryPaths.TestData("shortcuts"), "Text.txt.lnk"));
        var flags = BitConverter.ToUInt32(bytes, 0x14);

        const uint hasLinkTargetIdList = 0x01;
        const uint hasLinkInfo = 0x02;
        const uint hasRelativePath = 0x08;
        const uint isUnicode = 0x80;

        Assert.Equal(hasLinkTargetIdList, flags & hasLinkTargetIdList);
        Assert.Equal(hasLinkInfo, flags & hasLinkInfo);
        Assert.Equal(hasRelativePath, flags & hasRelativePath);
        Assert.Equal(isUnicode, flags & isUnicode);

        // RELATIVE_PATH を読み飛ばさずに消費できていること。飛ばすと後続の StringData がずれる。
        Assert.NotEqual(string.Empty, ShellLinkReader.Read(bytes, Ansi).Data!.RelativePath);
    }

    [Fact]
    public void ExplorerShortcut_ExtensionIsDerivedFromTargetPath()
    {
        var data = ReadReal("Excel.xlsx");

        Assert.Equal("xlsx", Core.Text.TextNormalizer.GetExtension(data.TargetPath));
        Assert.Equal("Excel.xlsx", Core.Text.TextNormalizer.GetDisplayName(data.TargetPath));
    }

    // ---- NAS（ネットワークドライブ）上の対象 ----
    //
    // LinkInfo が CommonNetworkRelativeLinkAndPathSuffix を持つ経路の実物。
    // 割り当てたドライブレター（N:）ではなく NetName + CommonPathSuffix の
    // UNC 形式へ組み立てるのが設計。
    //
    // テストが NAS のホスト名に依存しないよう、UNC の形と末尾だけで判定する。

    [Theory]
    [InlineData("NAS_Excel.xlsx", "Excel.xlsx")]
    [InlineData("NAS_PowerPoint.pptx", "PowerPoint.pptx")]
    [InlineData("NAS_Text.txt", "Text.txt")]
    [InlineData("NAS_Word.docx", "Word.docx")]
    [InlineData("NAS_Zip.zip", "Zip.zip")]
    public void NetworkShortcut_IsBuiltAsUncPath(string fixtureName, string targetName)
    {
        var data = ReadReal(fixtureName);

        Assert.StartsWith(@"\\", data.TargetPath, StringComparison.Ordinal);
        Assert.EndsWith($@"\TestData\{targetName}", data.TargetPath, StringComparison.Ordinal);
        Assert.False(data.IsDirectory);

        // 割り当てたドライブレターではなく UNC を採用していること。
        Assert.DoesNotMatch(@"^[A-Za-z]:", data.TargetPath);
    }

    [Fact]
    public void NetworkShortcut_UsesCommonNetworkRelativeLink()
    {
        var bytes = File.ReadAllBytes(Path.Combine(RepositoryPaths.TestData("shortcuts"), "NAS_Text.txt.lnk"));

        var linkInfo = 0x4C + 2 + BitConverter.ToUInt16(bytes, 0x4C);

        // LinkInfoHeaderSize は 0x1C。Unicode 版オフセットを持たない。
        Assert.Equal(0x1Cu, BitConverter.ToUInt32(bytes, linkInfo + 4));

        // LinkInfoFlags は CommonNetworkRelativeLinkAndPathSuffix のみ。
        // VolumeIDAndLocalBasePath は立たないので、LocalBasePath 経路では解決できない。
        const uint commonNetworkRelativeLinkAndPathSuffix = 0x02;
        Assert.Equal(commonNetworkRelativeLinkAndPathSuffix, BitConverter.ToUInt32(bytes, linkInfo + 8));

        // CommonNetworkRelativeLink の NetNameOffset が 0x14 のときは Unicode 版が無い。
        var cnrl = linkInfo + (int)BitConverter.ToUInt32(bytes, linkInfo + 20);
        Assert.Equal(0x14u, BitConverter.ToUInt32(bytes, cnrl + 8));
    }

    [Fact]
    public void NetworkShortcut_TargetPathKeyNormalizesToUnc()
    {
        // 集約キーが UNC のまま小文字化されること。
        var data = ReadReal("NAS_Text.txt");
        var key = Core.Text.TextNormalizer.NormalizePath(data.TargetPath);

        Assert.StartsWith(@"\\", key, StringComparison.Ordinal);
        Assert.EndsWith(@"\testdata\text.txt", key, StringComparison.Ordinal);
    }
}
