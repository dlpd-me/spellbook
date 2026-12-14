using Spellbook.Core.Domain;
using Spellbook.Platform.Windows.Shell;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>詳細パネルを開いたときの存在確認とサイズ取得。</summary>
public sealed class TargetInspectorTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "spellbook-inspector", Guid.NewGuid().ToString("N"));

    private readonly FileSystemTargetInspector _inspector = new();

    public TargetInspectorTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public void ExistingFile_ReportsExistsWithSize()
    {
        var path = Path.Combine(_directory, "memo.txt");
        File.WriteAllBytes(path, new byte[1234]);

        var result = _inspector.Inspect(path, TargetKind.File);

        Assert.Equal(ExistenceResult.Exists, result.Existence);
        Assert.Equal(1234, result.SizeBytes);
    }

    [Fact]
    public void EmptyFile_ReportsZeroNotNull()
    {
        // 0 バイトと「サイズ不明」は区別する。表示が変わるため。
        var path = Path.Combine(_directory, "empty.txt");
        File.WriteAllBytes(path, []);

        var result = _inspector.Inspect(path, TargetKind.File);

        Assert.Equal(ExistenceResult.Exists, result.Existence);
        Assert.Equal(0, result.SizeBytes);
    }

    [Fact]
    public void MissingFile_ReportsMissingWithoutSize()
    {
        var result = _inspector.Inspect(Path.Combine(_directory, "nothere.txt"), TargetKind.File);

        Assert.Equal(ExistenceResult.Missing, result.Existence);
        Assert.Null(result.SizeBytes);
    }

    [Fact]
    public void ExistingFolder_ReportsExistsWithoutSize()
    {
        // フォルダのサイズは取らない。配下の再帰列挙になるため。
        var result = _inspector.Inspect(_directory, TargetKind.Folder);

        Assert.Equal(ExistenceResult.Exists, result.Existence);
        Assert.Null(result.SizeBytes);

        // 日時は取れる。取らないのはサイズだけ。
        Assert.True(result.HasTimestamps);
    }

    [Fact]
    public void ExistingFile_ReportsTheTargetsOwnTimestamps()
    {
        // 要件「詳細パネル」。.lnk のヘッダではなく、対象そのものの日時を出す。
        var path = Path.Combine(_directory, "stamped.txt");
        File.WriteAllText(path, "x");

        var written = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Local);
        File.SetCreationTime(path, written.AddDays(-1));
        File.SetLastWriteTime(path, written);
        File.SetLastAccessTime(path, written.AddHours(2));

        var result = _inspector.Inspect(path, TargetKind.File);

        Assert.Equal(written.AddDays(-1), result.CreatedAt!.Value.LocalDateTime);
        Assert.Equal(written, result.ModifiedAt!.Value.LocalDateTime);
        Assert.Equal(written.AddHours(2), result.AccessedAt!.Value.LocalDateTime);
    }

    [Fact]
    public void MissingTarget_HasNoTimestamps()
    {
        var result = _inspector.Inspect(Path.Combine(_directory, "nothere.txt"), TargetKind.File);

        Assert.False(result.HasTimestamps);
    }

    [Fact]
    public void MissingFolder_ReportsMissing()
    {
        var result = _inspector.Inspect(Path.Combine(_directory, "nothere"), TargetKind.Folder);

        Assert.Equal(ExistenceResult.Missing, result.Existence);
        Assert.Null(result.SizeBytes);
    }

    [Fact]
    public void FileCheckedAsFolder_ReportsMissing()
    {
        // 種別は DB の値をそのまま渡す。取り違えても例外にはしない。
        var path = Path.Combine(_directory, "memo.txt");
        File.WriteAllText(path, "x");

        Assert.Equal(ExistenceResult.Missing, _inspector.Inspect(path, TargetKind.Folder).Existence);
    }

    [Fact]
    public void Timeout_GivesUpAndReturnsTheFallback()
    {
        // 応答が無いパスは「アクセスできません」にする。
        //
        // **実在するパスで時間切れを作らない。**打ち切りが起きるかどうかが
        // ファイルシステムの速さに左右され、間欠的に落ちる（実際に落とした）。
        // 返らない処理を渡して、待つ側の打ち切りだけを見る。
        // **破棄しない。**放置したスレッドは Set の後に Wait へ入ることがあり、
        // 破棄済みだと ObjectDisposedException でテストホストごと落ちる（実際に落とした）。
        var neverCompletes = new ManualResetEventSlim(false);

        try
        {
            var result = TimeBoxedWork.Run(
                () =>
                {
                    neverCompletes.Wait();
                    return TargetInspection.Inaccessible with { SizeBytes = 1 };
                },
                TimeSpan.Zero,
                TargetInspection.Inaccessible,
                "test");

            Assert.Equal(ExistenceResult.Inaccessible, result.Existence);
            Assert.Null(result.SizeBytes);
        }
        finally
        {
            // 放置したスレッドを終わらせる。実装は放置してよいが、テストは後片付けする。
            neverCompletes.Set();
        }
    }

    [Fact]
    public void CompletedWork_ReturnsItsResult()
    {
        var result = TimeBoxedWork.Run(() => 42, TimeSpan.FromSeconds(30), -1, "test");

        Assert.Equal(42, result);
    }

    public void Dispose()
    {
        _inspector.Dispose();

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
