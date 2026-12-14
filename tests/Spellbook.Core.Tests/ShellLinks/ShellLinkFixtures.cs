using System.Text;

namespace Spellbook.Core.Tests.ShellLinks;

/// <summary>
/// <c>tests/data/shortcuts/</c> に置く固定 <c>.lnk</c> の定義。
/// </summary>
/// <remarks>
/// バイト列の唯一の情報源はここ。ファイルはこの定義から生成し、
/// <see cref="ShellLinkFixtureTests"/> が内容の一致を検証する。
/// 意味の説明は <c>tests/data/shortcuts/README.md</c>。
/// </remarks>
internal static class ShellLinkFixtures
{
    /// <summary>固定の FILETIME。2026-08-09T04:12:33.120Z。</summary>
    internal static readonly ulong SampleFileTime =
        (ulong)new DateTime(2026, 8, 9, 4, 12, 33, 120, DateTimeKind.Utc).ToFileTimeUtc();

    internal static IReadOnlyDictionary<string, ShellLinkBinaryBuilder> All { get; } =
        new Dictionary<string, ShellLinkBinaryBuilder>(StringComparer.Ordinal)
        {
            ["local-file"] = new()
            {
                TargetIdListSize = 32,
                LocalBasePath = @"C:\Users\taro\Documents\議事録.docx",
                RelativePath = @"..\..\Documents\議事録.docx",
                WorkingDirectory = @"C:\Users\taro\Documents",
                CreationTime = SampleFileTime,
                WriteTime = SampleFileTime,
                AccessTime = SampleFileTime,
            },

            ["local-folder"] = new()
            {
                TargetIdListSize = 24,
                LocalBasePath = @"C:\Users\taro\Documents\会議",
                IsDirectory = true,
                CreationTime = SampleFileTime,
                WriteTime = SampleFileTime,
            },

            ["unc-file"] = new()
            {
                NetName = @"\\fileserver\keiri",
                CommonPathSuffix = @"2026\予算.xlsx",
                CreationTime = SampleFileTime,
                WriteTime = SampleFileTime,
            },

            ["with-icon-location"] = new()
            {
                LocalBasePath = @"C:\Program Files\Tool\tool.exe",
                IconLocation = @"C:\Program Files\Tool\icons.dll",
                IconIndex = 3,
            },

            ["partial-string-data"] = new()
            {
                // NAME_STRING と WORKING_DIR と ICON_LOCATION を持たない。
                LocalBasePath = @"C:\app\tool.exe",
                RelativePath = @"..\app\tool.exe",
                Arguments = "--only-arguments",
            },

            ["ansi"] = new()
            {
                Unicode = false,
                AnsiEncoding = ShiftJis,
                LinkInfoUnicodeOffsets = false,
                LocalBasePath = @"C:\データ\報告書.txt",
                Name = "コメント",
            },

            ["with-hotkey"] = new()
            {
                LocalBasePath = @"C:\app\tool.exe",
                HotKey = 0x0641, // Ctrl + Alt + A
            },

            ["zero-timestamps"] = new()
            {
                LocalBasePath = @"C:\a.txt",
            },

            ["no-link-info"] = new()
            {
                // LinkTargetIDList のみ。対象パスを取り出せない。
                TargetIdListSize = 16,
            },

            ["invalid-signature"] = new()
            {
                LocalBasePath = @"C:\a.txt",
                CorruptClsid = true,
            },
        };

    internal static Encoding ShiftJis
    {
        get
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(932);
        }
    }

    /// <summary>リポジトリ内の <c>tests/data/shortcuts</c> の絶対パス。</summary>
    internal static string Directory => RepositoryPaths.TestData("shortcuts");
}
