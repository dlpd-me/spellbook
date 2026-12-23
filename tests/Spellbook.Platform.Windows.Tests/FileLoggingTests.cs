using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Spellbook.Core.Settings;
using Spellbook.Platform.Windows.Logging;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>ログ基盤のテスト。</summary>
public sealed class FileLoggingTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "spellbook-logs", Guid.NewGuid().ToString("N"));

    private FileLoggerOptions Options(LogLevel level = LogLevel.Information, int retentionDays = 7) =>
        new() { Directory = _directory, MinimumLevel = level, RetentionDays = retentionDays };

    private async Task<string> WriteAndReadAsync(
        Action<ILogger> write,
        FileLoggerOptions? options = null,
        Func<Exception, string?>? describeException = null)
    {
        var provider = new FileLoggerProvider(options ?? Options(), describeException);
        write(provider.CreateLogger("Spellbook.Test"));
        await provider.Writer.FlushAsync(TimeSpan.FromSeconds(5));

        var file = Directory.GetFiles(_directory, "spellbook-*.log").Single();
        return File.ReadAllText(file);
    }

    [Fact]
    public async Task Log_UsesTheDefinedFormat()
    {
        // {時刻} [{水準}] {カテゴリ} {メッセージ}
        var text = await WriteAndReadAsync(l => l.LogInformation("走査を開始します"));

        Assert.Contains("[INFO] Spellbook.Test 走査を開始します", text, StringComparison.Ordinal);

        // 時刻は ISO 8601 のローカル時刻（オフセット付き）。
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}[+-]\d{2}:\d{2} \[INFO\]", text);
    }

    [Fact]
    public async Task FileName_FollowsTheDatePattern()
    {
        var provider = new FileLoggerProvider(Options());
        provider.CreateLogger("t").LogInformation("x");
        await provider.Writer.FlushAsync(TimeSpan.FromSeconds(5));

        var name = Path.GetFileName(Directory.GetFiles(_directory).Single());
        Assert.Equal($"spellbook-{DateTime.Now:yyyyMMdd}.log", name);
    }

    [Theory]
    [InlineData(LogLevel.Warning, LogLevel.Information, false)]
    [InlineData(LogLevel.Warning, LogLevel.Warning, true)]
    [InlineData(LogLevel.Warning, LogLevel.Error, true)]
    [InlineData(LogLevel.Debug, LogLevel.Debug, true)]
    public async Task MinimumLevel_IsHonoured(LogLevel minimum, LogLevel written, bool expected)
    {
        var provider = new FileLoggerProvider(Options(minimum));
        provider.CreateLogger("t").Log(written, "メッセージ");
        await provider.Writer.FlushAsync(TimeSpan.FromSeconds(5));

        var files = Directory.GetFiles(_directory, "spellbook-*.log");
        var text = files.Length == 0 ? string.Empty : File.ReadAllText(files[0]);

        Assert.Equal(expected, text.Contains("メッセージ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Exception_IsRecordedWithTypeMessageAndStackTrace()
    {
        Exception captured;
        try
        {
            throw new InvalidOperationException("失敗しました");
        }
        catch (Exception ex)
        {
            captured = ex;
        }

        var text = await WriteAndReadAsync(l => l.LogError(captured, "処理に失敗"));

        Assert.Contains("System.InvalidOperationException: 失敗しました", text, StringComparison.Ordinal);
        Assert.Contains("FileLoggingTests", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Win32Exception_IncludesNativeErrorCode()
    {
        // 例外のログ。
        var text = await WriteAndReadAsync(l => l.LogWarning(new Win32Exception(1409), "登録に失敗"));

        Assert.Contains("NativeErrorCode=1409", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DescribeException_IsAppendedToEachException()
    {
        // 型で受けられない例外の補足（SqliteErrorCode など）は外から渡す。内側の例外にも効く。
        var exception = new InvalidOperationException("外側", new ArithmeticException("内側"));

        var text = await WriteAndReadAsync(
            l => l.LogError(exception, "失敗"),
            describeException: e => e is ArithmeticException ? "SqliteErrorCode=5" : null);

        Assert.Contains("System.ArithmeticException: 内側 (SqliteErrorCode=5)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("外側 (", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InnerException_IsRecorded()
    {
        var exception = new InvalidOperationException("外側", new ArithmeticException("内側"));

        var text = await WriteAndReadAsync(l => l.LogError(exception, "失敗"));

        Assert.Contains("外側", text, StringComparison.Ordinal);
        Assert.Contains("System.ArithmeticException: 内側", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConcurrentWrites_AreAllRecorded()
    {
        // 書き込みは非同期キューで直列化する。取りこぼしが無いこと。
        var provider = new FileLoggerProvider(Options());
        var logger = provider.CreateLogger("t");

        Parallel.For(0, 500, i => logger.LogInformation("行 {Index}", i));
        await provider.Writer.FlushAsync(TimeSpan.FromSeconds(10));

        var text = File.ReadAllText(Directory.GetFiles(_directory, "spellbook-*.log").Single());
        Assert.Equal(500, text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task FileSizeLimit_SwitchesToNumberedFile()
    {
        // 10 MB 相当を超えたら -1、-2 の連番へ。テストでは上限を小さくする。
        var options = Options() with { MaxFileSizeBytes = 2000 };
        var provider = new FileLoggerProvider(options);
        var logger = provider.CreateLogger("t");

        // 切り替えの判定は書き込みのたびに行うため、まとめて 1 回で書くと発生しない。
        // 実運用と同じく、少しずつ流し込む。
        for (var i = 0; i < 60; i++)
        {
            logger.LogInformation("十分に長いメッセージを書いてファイルサイズを稼ぐ {Index}", i);
            await provider.Writer.WaitForIdleAsync(TimeSpan.FromSeconds(1));
        }

        await provider.Writer.FlushAsync(TimeSpan.FromSeconds(5));

        var files = Directory.GetFiles(_directory, "spellbook-*.log");
        Assert.True(files.Length > 1, $"連番へ切り替わっていない（{files.Length} ファイル）");
        Assert.Contains(files, f => Path.GetFileName(f).Contains("-1.log", StringComparison.Ordinal));
    }

    // ---- 保持日数----

    [Fact]
    public void PruneOldFiles_DeletesBeyondRetention()
    {
        Directory.CreateDirectory(_directory);
        var today = new DateOnly(2026, 8, 11);

        foreach (var offset in new[] { 0, 3, 7, 8, 30 })
        {
            var date = today.AddDays(-offset);
            File.WriteAllText(Path.Combine(_directory, FileLogWriter.BuildFileName(date, 0)), "x");
        }

        var deleted = FileLogWriter.PruneOldFiles(_directory, retentionDays: 7, today);

        Assert.Equal(2, deleted);
        var remaining = Directory.GetFiles(_directory).Select(Path.GetFileName).ToArray();
        Assert.Contains("spellbook-20260811.log", remaining);
        Assert.Contains("spellbook-20260804.log", remaining);
        Assert.DoesNotContain("spellbook-20260803.log", remaining);
    }

    [Fact]
    public void PruneOldFiles_ZeroMeansKeepEverything()
    {
        // 0 で削除しない。
        Directory.CreateDirectory(_directory);
        var today = new DateOnly(2026, 8, 11);
        File.WriteAllText(Path.Combine(_directory, FileLogWriter.BuildFileName(today.AddDays(-999), 0)), "x");

        Assert.Equal(0, FileLogWriter.PruneOldFiles(_directory, retentionDays: 0, today));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void PruneOldFiles_IgnoresUnrelatedFiles()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "readme.txt"), "x");
        File.WriteAllText(Path.Combine(_directory, "spellbook-notadate.log"), "x");

        FileLogWriter.PruneOldFiles(_directory, retentionDays: 1, new DateOnly(2026, 8, 11));

        Assert.Equal(2, Directory.GetFiles(_directory).Length);
    }

    [Fact]
    public void PruneOldFiles_HandlesNumberedFiles()
    {
        Directory.CreateDirectory(_directory);
        var today = new DateOnly(2026, 8, 11);
        File.WriteAllText(Path.Combine(_directory, FileLogWriter.BuildFileName(today.AddDays(-30), 2)), "x");

        Assert.Equal(1, FileLogWriter.PruneOldFiles(_directory, retentionDays: 7, today));
    }

    // ---- 水準の解決----

    [Fact]
    public void EnvironmentVariable_OverridesTheSetting()
    {
        Environment.SetEnvironmentVariable(FileLoggerOptions.LevelEnvironmentVariable, "Debug");
        try
        {
            var options = FileLoggerOptions.FromSettings(
                new LoggingSettings { Level = LogLevelSetting.Error }, _directory);

            Assert.Equal(LogLevel.Debug, options.MinimumLevel);
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileLoggerOptions.LevelEnvironmentVariable, null);
        }
    }

    [Theory]
    [InlineData(LogLevelSetting.Debug, LogLevel.Debug)]
    [InlineData(LogLevelSetting.Information, LogLevel.Information)]
    [InlineData(LogLevelSetting.Warning, LogLevel.Warning)]
    [InlineData(LogLevelSetting.Error, LogLevel.Error)]
    public void SettingLevel_IsMapped(LogLevelSetting setting, LogLevel expected)
    {
        var options = FileLoggerOptions.FromSettings(new LoggingSettings { Level = setting }, _directory);

        Assert.Equal(expected, options.MinimumLevel);
    }

    [Fact]
    public void InvalidEnvironmentVariable_FallsBackToTheSetting()
    {
        Environment.SetEnvironmentVariable(FileLoggerOptions.LevelEnvironmentVariable, "Verbose");
        try
        {
            var options = FileLoggerOptions.FromSettings(
                new LoggingSettings { Level = LogLevelSetting.Warning }, _directory);

            Assert.Equal(LogLevel.Warning, options.MinimumLevel);
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileLoggerOptions.LevelEnvironmentVariable, null);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
        }
    }
}
