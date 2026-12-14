using Spellbook.Core.Domain;
using Spellbook.Platform.Windows.Folders;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>
/// フォルダの列挙。
/// </summary>
public sealed class FolderEnumeratorTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "spellbook-folder", Guid.NewGuid().ToString("N"));

    private readonly DirectoryFolderEnumerator _enumerator = new();

    public FolderEnumeratorTests() => Directory.CreateDirectory(_directory);

    private string CreateFile(string name, FileAttributes? attributes = null)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, "x");

        if (attributes is { } value)
        {
            File.SetAttributes(path, value);
        }

        return path;
    }

    private string CreateFolder(string name)
    {
        var path = Path.Combine(_directory, name);
        Directory.CreateDirectory(path);
        return path;
    }

    // ---- 1 回の走査で名前・種別・日時が揃う ----

    [Fact]
    public async Task Enumerate_ReturnsNameKindAndModifiedTime()
    {
        var file = CreateFile("memo.txt");
        CreateFolder("sub");

        var result = await _enumerator.EnumerateAsync(_directory);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Entries.Count);

        var entry = Assert.Single(result.Entries, e => e.Name == "memo.txt");
        Assert.Equal(TargetKind.File, entry.Kind);
        Assert.Equal(file, entry.Path);

        // **列挙で得た日時をそのまま使う**（1 件ずつ stat しない）。
        Assert.Equal(File.GetLastWriteTime(file), entry.ModifiedAt.LocalDateTime);

        Assert.Equal(TargetKind.Folder, Assert.Single(result.Entries, e => e.Name == "sub").Kind);
    }

    [Fact]
    public async Task Enumerate_ReturnsTheSizeForFilesOnly()
    {
        var path = Path.Combine(_directory, "data.bin");
        File.WriteAllBytes(path, new byte[1234]);
        CreateFile("empty.txt", null);
        File.WriteAllBytes(Path.Combine(_directory, "empty.txt"), []);
        CreateFolder("sub");

        var result = await _enumerator.EnumerateAsync(_directory);

        // **同じ列挙から取れる**。1 件ずつ触りにいかない。
        Assert.Equal(1234, Assert.Single(result.Entries, e => e.Name == "data.bin").SizeBytes);

        // 0 バイトと「無い」は別（空のファイル）。
        Assert.Equal(0, Assert.Single(result.Entries, e => e.Name == "empty.txt").SizeBytes);

        // フォルダは持たない。配下の再帰列挙になるため。
        Assert.Null(Assert.Single(result.Entries, e => e.Name == "sub").SizeBytes);
    }

    [Fact]
    public async Task Enumerate_MarksHiddenAndSystemTheSame()
    {
        CreateFile("hidden.txt", FileAttributes.Hidden);
        CreateFile("system.txt", FileAttributes.System);
        CreateFile("plain.txt");

        var result = await _enumerator.EnumerateAsync(_directory);

        Assert.True(Assert.Single(result.Entries, e => e.Name == "hidden.txt").IsHidden);
        Assert.True(Assert.Single(result.Entries, e => e.Name == "system.txt").IsHidden);
        Assert.False(Assert.Single(result.Entries, e => e.Name == "plain.txt").IsHidden);
    }

    [Fact]
    public async Task Enumerate_DoesNotRecurse()
    {
        var sub = CreateFolder("sub");
        File.WriteAllText(Path.Combine(sub, "deep.txt"), "x");

        var result = await _enumerator.EnumerateAsync(_directory);

        // 直下だけ。再帰的にはたどらない（要件）。
        Assert.Equal("sub", Assert.Single(result.Entries).Name);
    }

    // ---- 進捗----

    [Fact]
    public async Task Enumerate_ReportsTheLoadedCount_NotAPercentage()
    {
        for (var i = 0; i < DirectoryFolderEnumerator.ProgressInterval + 5; i++)
        {
            CreateFile($"f{i:000}.txt");
        }

        var reports = new List<int>();
        var result = await _enumerator.EnumerateAsync(
            _directory, new Progress<int>(reports.Add));

        Assert.True(result.Succeeded);

        // Progress<int> は同期文脈が無いとスレッドプールへ投げるため、到着を待ち合わせる。
        // 最後の 1 回（完了時の総数）は必ず届く。
        await WaitForAsync(() => reports.Contains(result.Entries.Count));

        // **読めた件数だけを増やす。**総数を先に数えると待ち時間が 2 倍になる。
        Assert.All(reports, count => Assert.InRange(count, 0, result.Entries.Count));
    }

    // ---- 中止----

    [Fact]
    public async Task Enumerate_CanBeCancelled_AndDoesNotReturnPartialResults()
    {
        CreateFile("a.txt");

        using var source = new CancellationTokenSource();
        await source.CancelAsync();

        // 中止は失敗ではない。呼び出し側が中止前の階層へ戻すため、例外で伝える。
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _enumerator.EnumerateAsync(_directory, cancellationToken: source.Token));
    }

    // ---- 失敗----

    [Fact]
    public async Task Enumerate_MissingFolder_FailsWithoutThrowing()
    {
        var result = await _enumerator.EnumerateAsync(Path.Combine(_directory, "no-such-folder"));

        Assert.False(result.Succeeded);
        Assert.Equal(FolderFailureReason.NotFound, result.Reason);
        Assert.Empty(result.Entries);
    }

    [Fact]
    public void Classify_SeparatesTheReasonsForTheLog()
    {
        // **画面では区別しないが、ログには残す**。分類はここで決まる。
        Assert.Equal(
            FolderFailureReason.NotFound,
            DirectoryFolderEnumerator.Classify(new DirectoryNotFoundException()));

        Assert.Equal(
            FolderFailureReason.AccessDenied,
            DirectoryFolderEnumerator.Classify(new UnauthorizedAccessException()));

        // ERROR_BAD_NETPATH
        Assert.Equal(
            FolderFailureReason.NetworkUnavailable,
            DirectoryFolderEnumerator.Classify(new IOException("bad net path", unchecked((int)0x80070035))));

        Assert.Equal(
            FolderFailureReason.Failed,
            DirectoryFolderEnumerator.Classify(new IOException("other")));
    }

    // ---- 空----

    [Fact]
    public async Task Enumerate_EmptyFolder_SucceedsWithZeroEntries()
    {
        var result = await _enumerator.EnumerateAsync(CreateFolder("empty"));

        // 「空」と「開けない」を呼び出し側で分けられる必要がある。
        Assert.True(result.Succeeded);
        Assert.Empty(result.Entries);
    }

    /// <summary>
    /// 条件が満たされるまで待つ。
    /// </summary>
    /// <remarks>
    /// <c>Progress&lt;T&gt;</c> の投稿はスレッドプール経由で、いつ届くかを決められない。
    /// 固定時間の <c>Task.Delay</c> で待つと CPU を奪われたときに落ちるため、
    /// 条件で待ち合わせる。
    /// </remarks>
    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("進捗の通知が届きませんでした。");
            }

            await Task.Delay(10);
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                foreach (var path in Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                }

                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // 後始末の失敗でテストを落とさない。
        }
    }
}
