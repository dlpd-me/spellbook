using Spellbook.Core.ShellLinks;
using Xunit;

namespace Spellbook.Core.Tests.ShellLinks;

/// <summary>
/// <c>tests/data/shortcuts/</c> の固定 <c>.lnk</c> が定義と一致し、期待どおり解析できることを確認する。
/// </summary>
/// <remarks>
/// 実環境の Recent フォルダに依存しない。
/// 定義を変えたときは環境変数 <c>SPELLBOOK_UPDATE_FIXTURES=1</c> を付けて実行すると再生成する。
/// </remarks>
public sealed class ShellLinkFixtureTests
{
    private static bool ShouldUpdate =>
        Environment.GetEnvironmentVariable("SPELLBOOK_UPDATE_FIXTURES") == "1";

    [Fact]
    public void CommittedFiles_MatchDefinitions()
    {
        var directory = ShellLinkFixtures.Directory;
        System.IO.Directory.CreateDirectory(directory);

        var mismatches = new List<string>();
        foreach (var (name, builder) in ShellLinkFixtures.All)
        {
            var path = Path.Combine(directory, name + ".lnk");
            var expected = builder.Build();

            if (ShouldUpdate)
            {
                File.WriteAllBytes(path, expected);
                continue;
            }

            if (!File.Exists(path))
            {
                mismatches.Add($"{name}.lnk が無い");
                continue;
            }

            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(expected))
            {
                mismatches.Add($"{name}.lnk の内容が定義と違う");
            }
        }

        Assert.True(
            mismatches.Count == 0,
            $"SPELLBOOK_UPDATE_FIXTURES=1 で再生成すること。{string.Join(" / ", mismatches)}");
    }

    [Theory]
    [InlineData("local-file", @"C:\Users\taro\Documents\議事録.docx", false)]
    [InlineData("local-folder", @"C:\Users\taro\Documents\会議", true)]
    [InlineData("unc-file", @"\\fileserver\keiri\2026\予算.xlsx", false)]
    [InlineData("with-icon-location", @"C:\Program Files\Tool\tool.exe", false)]
    [InlineData("partial-string-data", @"C:\app\tool.exe", false)]
    [InlineData("with-hotkey", @"C:\app\tool.exe", false)]
    [InlineData("zero-timestamps", @"C:\a.txt", false)]
    public void Fixture_IsParsedAsExpected(string name, string expectedPath, bool expectedIsDirectory)
    {
        var result = ShellLinkReader.Read(ReadFixture(name));

        Assert.True(result.IsSuccess, $"{name}: {result.Error}");
        Assert.Equal(expectedPath, result.Data.TargetPath);
        Assert.Equal(expectedIsDirectory, result.Data.IsDirectory);
    }

    [Fact]
    public void AnsiFixture_NeedsTheSystemCodePage()
    {
        var result = ShellLinkReader.Read(ReadFixture("ansi"), ShellLinkFixtures.ShiftJis);

        Assert.True(result.IsSuccess, $"{result.Error}");
        Assert.Equal(@"C:\データ\報告書.txt", result.Data.TargetPath);
        Assert.Equal("コメント", result.Data.Name);
    }

    [Theory]
    [InlineData("no-link-info", ShellLinkReadError.NoTargetPath)]
    [InlineData("invalid-signature", ShellLinkReadError.InvalidSignature)]
    public void BrokenFixture_IsRejected(string name, ShellLinkReadError expected) =>
        Assert.Equal(expected, ShellLinkReader.Read(ReadFixture(name)).Error);

    private static byte[] ReadFixture(string name) =>
        File.ReadAllBytes(Path.Combine(ShellLinkFixtures.Directory, name + ".lnk"));
}
