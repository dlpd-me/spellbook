using System.Text;
using Spellbook.Core.Domain;
using Spellbook.Platform.Windows.Sync;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>全件走査のテスト。</summary>
public sealed class RecentFolderScannerTests
{
    [Fact]
    public async Task Scan_ReadsAllShortcutsInFolder()
    {
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("Text.txt");
        folder.CopyFixture("Word.docx");
        folder.CopyFixture("real-local-folder");

        var entries = await new RecentFolderScanner(folder.Path).ScanEntriesAsync();

        Assert.Equal(3, entries.Count);
    }

    [Fact]
    public async Task Scan_MapsTargetAndKind()
    {
        // 対象パスがエンコーディングに依存しない組み合わせで種別と拡張子を確かめる。
        // 実物の ASCII（LocalBasePath は ANSI）と、合成の Unicode フォルダ。
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("real-local-file-ascii");
        folder.CopyFixture("local-folder");

        var entries = await new RecentFolderScanner(folder.Path).ScanEntriesAsync();

        var file = entries.Single(e => e.TargetKind == TargetKind.File);
        Assert.Equal(@"C:\SpellbookFixtures\Documents\report.txt", file.TargetPath);
        Assert.Equal("report.txt", file.DisplayName);
        Assert.Equal("txt", file.Extension);

        var directory = entries.Single(e => e.TargetKind == TargetKind.Folder);
        Assert.Equal(@"C:\Users\taro\Documents\会議", directory.TargetPath);
        Assert.Equal(string.Empty, directory.Extension);
    }

    [Fact]
    public async Task Scan_DecodesAnsiPathsWithTheSystemCodePage()
    {
        // 実物の Recent の .lnk は対象パスをシステム既定のコードページで格納する。
        // 走査はそのコードページで復号する。
        //
        // 期待値を `議事録.docx` と直に書くと、CP932 の端末でしか通らない。
        // 実際 CI（CP1252）で `‹cŽ–˜^.docx` になって落ちた。
        // ここではフィクスチャのバイト列（CP932）を実行機のコードページで復号した結果を
        // 期待値とする。こうすると、どの端末でも「システム既定で復号している」ことを検証できる。
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("real-local-file-japanese");

        var entries = await new RecentFolderScanner(folder.Path).ScanEntriesAsync();

        var expected = ReencodeFromShiftJis(@"C:\SpellbookFixtures\Documents\議事録.docx");

        var file = Assert.Single(entries);
        Assert.Equal(expected, file.TargetPath);
        Assert.Equal("docx", file.Extension);
    }

    /// <summary>CP932 で符号化し、実行機の ANSI コードページで復号し直す。</summary>
    private static string ReencodeFromShiftJis(string value)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var bytes = Encoding.GetEncoding(932).GetBytes(value);

        return RecentEntryMapper.SystemAnsiEncoding.GetString(bytes);
    }

    [Fact]
    public async Task Scan_UsesShortcutFileTimestamps()
    {
        // shortcut_created_at / shortcut_modified_at はフォルダ列挙で得た FileInfo から取る。
        using var folder = TestRecentFolder.Create();
        var path = folder.CopyFixture("Text.txt");

        var created = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Local);
        var modified = new DateTime(2026, 5, 6, 7, 8, 9, DateTimeKind.Local);
        File.SetCreationTime(path, created);
        File.SetLastWriteTime(path, modified);

        var entry = Assert.Single(await new RecentFolderScanner(folder.Path).ScanEntriesAsync());

        Assert.Equal(created, entry.ShortcutCreatedAt.DateTime);
        Assert.Equal(modified, entry.ShortcutModifiedAt.DateTime);

        // last_used_at の第一候補は .lnk 自身の更新日時。
        Assert.Equal(modified, entry.LastUsedAt.DateTime);
        Assert.Equal(20260506, entry.LastUsedDate);
        Assert.Equal(20260304, entry.ShortcutCreatedDate);
    }

    [Fact]
    public async Task Scan_RegistersLinkStateAsUnknown()
    {
        // 同期では存在確認をしない。
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("Text.txt");

        var entry = Assert.Single(await new RecentFolderScanner(folder.Path).ScanEntriesAsync());

        Assert.Equal(LinkState.Unknown, entry.LinkState);
    }

    [Fact]
    public async Task Scan_IgnoresNonShortcutFiles()
    {
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("Text.txt");
        folder.WriteFile("notes.txt");
        folder.WriteFile("data.json");

        Assert.Single(await new RecentFolderScanner(folder.Path).ScanEntriesAsync());
    }

    [Fact]
    public async Task Scan_IgnoresSubdirectories()
    {
        // AutomaticDestinations / CustomDestinations は対象外。
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("Text.txt");

        var sub = Path.Combine(folder.Path, "AutomaticDestinations");
        Directory.CreateDirectory(sub);
        File.Copy(
            Path.Combine(TestRecentFolder.FixtureDirectory, "Word.docx.lnk"),
            Path.Combine(sub, "Word.docx.lnk"));

        Assert.Single(await new RecentFolderScanner(folder.Path).ScanEntriesAsync());
    }

    [Fact]
    public async Task Scan_SkipsUnreadableShortcutsAndContinues()
    {
        // 読み取り不可の扱い。1 件をスキップして処理は継続する。
        using var folder = TestRecentFolder.Create();
        folder.CopyFixture("Text.txt");
        folder.WriteBrokenShortcut("broken.lnk");
        folder.CopyFixture("invalid-signature", "also-broken");
        folder.CopyFixture("Word.docx");

        var results = await new RecentFolderScanner(folder.Path).ScanAsync();

        Assert.Equal(4, results.Count);
        Assert.Equal(2, results.Count(r => r.IsSuccess));
        Assert.Equal(2, results.Count(r => !r.IsSuccess));
    }

    [Fact]
    public async Task Scan_MissingFolderReturnsEmpty()
    {
        var scanner = new RecentFolderScanner(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));

        Assert.Empty(await scanner.ScanEntriesAsync());
    }

    [Fact]
    public async Task Scan_EmptyFolderReturnsEmpty()
    {
        using var folder = TestRecentFolder.Create();

        Assert.Empty(await new RecentFolderScanner(folder.Path).ScanEntriesAsync());
    }

    [Fact]
    public async Task Scan_ReadsWhileFileIsHeldOpenByAnotherProcess()
    {
        // 共有指定して開くため、他プロセスが掴んでいても読める。
        using var folder = TestRecentFolder.Create();
        var path = folder.CopyFixture("Text.txt");

        using var holder = new FileStream(
            path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

        Assert.Single(await new RecentFolderScanner(folder.Path).ScanEntriesAsync());
    }

    [Fact]
    public async Task ReadWithRetry_SucceedsOnReadableFile()
    {
        using var folder = TestRecentFolder.Create();
        var path = folder.CopyFixture("Text.txt");

        var result = await new RecentFolderScanner(folder.Path).ReadWithRetryAsync(path);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task ReadWithRetry_GivesUpAfterThreeAttempts()
    {
        using var folder = TestRecentFolder.Create();
        var path = folder.WriteBrokenShortcut("broken.lnk");

        var result = await new RecentFolderScanner(folder.Path).ReadWithRetryAsync(path);

        Assert.False(result.IsSuccess);
    }

    [Theory]
    [InlineData("a.lnk", true)]
    [InlineData("a.LNK", true)]
    [InlineData("a.Lnk", true)]
    [InlineData("a.txt", false)]
    [InlineData("a.lnk.txt", false)]
    [InlineData("lnk", false)]
    public void IsShortcut_ComparesExtensionIgnoringCase(string fileName, bool expected) =>
        Assert.Equal(expected, RecentFolderScanner.IsShortcut(fileName));
}
