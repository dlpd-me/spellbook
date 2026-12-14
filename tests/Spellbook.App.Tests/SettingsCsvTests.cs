using Microsoft.Win32;
using Spellbook.App.ViewModels;
using Spellbook.Core.Domain;
using Spellbook.Core.Settings;
using Spellbook.Data;
using Spellbook.Platform.Windows.Settings;
using Spellbook.Platform.Windows.Startup;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>設定画面の CSV 導線のテスト。</summary>
public sealed class SettingsCsvTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "spellbook-csv-vm", Guid.NewGuid().ToString("N"));

    private readonly string _registryKey = @"Software\SpellbookTests\" + Guid.NewGuid().ToString("N");

    private SqliteConnectionFactory _factory = null!;
    private WriteQueue _writeQueue = null!;
    private SqliteRecentEntryRepository _repository = null!;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);

        _factory = new SqliteConnectionFactory(Path.Combine(_directory, "recent.db"));
        using (var connection = _factory.CreateAndOpen())
        {
            Data.Schema.SchemaMigrator.Migrate(connection);
        }

        _writeQueue = new WriteQueue(_factory);
        _repository = new SqliteRecentEntryRepository(_factory, _writeQueue);

        return Task.CompletedTask;
    }

    private SettingsViewModel Create(bool isReadOnly = false) =>
        new(new SettingsService(Path.Combine(_directory, SettingsService.FileName)),
            new LoginStartupRegistration(_registryKey),
            new SettingsState(Settings.Default),
            hotKey: null,
            _repository,
            new CsvImportApplier(_writeQueue),
            isReadOnly);

    private static RecentEntry Entry(string targetPath)
    {
        var now = new DateTimeOffset(2026, 8, 11, 12, 0, 0, TimeSpan.FromHours(9));

        return RecentEntryFactory.WithDerived(new RecentEntry
        {
            ShortcutCreatedDate = 0,
            TargetPathKey = string.Empty,
            TargetPath = targetPath,
            DisplayName = Core.Text.TextNormalizer.GetDisplayName(targetPath),
            DisplayNameKey = string.Empty,
            TargetKind = TargetKind.File,
            Extension = Core.Text.TextNormalizer.GetExtension(targetPath),
            ShortcutPath = @"C:\Recent\x.lnk",
            ShortcutCreatedAt = now,
            ShortcutModifiedAt = now,
            LastUsedAt = now,
            LastUsedDate = 0,
            LastSyncedAt = now,
        });
    }

    [Fact]
    public async Task Export_WritesAllRecords()
    {
        await _repository.UpsertAsync([Entry(@"C:\a\1.txt"), Entry(@"C:\a\2.txt")]);
        var viewModel = Create();
        var path = Path.Combine(_directory, "out.csv");

        Assert.True(await viewModel.ExportAsync(path));

        var text = await File.ReadAllTextAsync(path);
        Assert.Contains(@"C:\a\1.txt", text, StringComparison.Ordinal);
        Assert.Contains(@"C:\a\2.txt", text, StringComparison.Ordinal);
        Assert.Equal("2 件を書き出しました", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Export_WritesBomAndCrlf()
    {
        await _repository.UpsertAsync([Entry(@"C:\a\1.txt")]);
        var path = Path.Combine(_directory, "out.csv");

        await Create().ExportAsync(path);

        var bytes = await File.ReadAllBytesAsync(path);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Contains("\r\n", await File.ReadAllTextAsync(path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_LeavesNoTemporaryFile()
    {
        // 一時ファイルへ書き出してから移す。
        var path = Path.Combine(_directory, "out.csv");
        await Create().ExportAsync(path);

        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task Export_FailureIsReported()
    {
        // 存在しないフォルダへ書こうとして失敗させる。
        var viewModel = Create();
        var path = Path.Combine(_directory, "missing", "out.csv");

        Assert.False(await viewModel.ExportAsync(path));
        Assert.Contains("書き出しに失敗しました", viewModel.StatusMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_AddsRecordsAndReportsCounts()
    {
        var path = Path.Combine(_directory, "in.csv");
        await Create().ExportAsync(path);

        await _repository.UpsertAsync([Entry(@"C:\a\1.txt")]);
        await Create().ExportAsync(path);

        await using var other = new WriteQueue(new SqliteConnectionFactory(Path.Combine(_directory, "recent.db")));
        var viewModel = Create();

        Assert.True(await viewModel.ImportAsync(path));
        Assert.Contains("更新 1 件", viewModel.StatusMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_RejectsInvalidCsvWithoutTouchingTheDatabase()
    {
        // 1 行でもエラーがあれば DB を一切変更しない。
        await _repository.UpsertAsync([Entry(@"C:\a\keep.txt")]);
        var path = Path.Combine(_directory, "bad.csv");
        await File.WriteAllTextAsync(path, "target_path\r\nC:\\a\\b.txt\r\n");

        var viewModel = Create();

        Assert.False(await viewModel.ImportAsync(path));
        Assert.Contains("読み込めませんでした", viewModel.StatusMessage!, StringComparison.Ordinal);
        Assert.Equal(1, await _repository.CountAsync());
    }

    [Fact]
    public async Task Import_ErrorMessageIncludesLineNumbers()
    {
        var path = Path.Combine(_directory, "bad.csv");
        await File.WriteAllTextAsync(
            path,
            "shortcut_path,target_path,target_kind,shortcut_created_at,shortcut_modified_at\r\n"
            + "C:\\r\\x.lnk,C:\\a\\b.txt,File,bad-date,2026-08-11T12:00:00.000+09:00\r\n");

        var viewModel = Create();
        await viewModel.ImportAsync(path);

        Assert.Contains("2 行目", viewModel.StatusMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_MissingFileIsReported()
    {
        var viewModel = Create();

        Assert.False(await viewModel.ImportAsync(Path.Combine(_directory, "nope.csv")));
        Assert.Contains("読み込めませんでした", viewModel.StatusMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_IsDisabledInReadOnlyMode()
    {
        // 読み取り専用ではインポート不可。
        var path = Path.Combine(_directory, "in.csv");
        await Create().ExportAsync(path);

        var viewModel = Create(isReadOnly: true);

        Assert.False(viewModel.CanImport);
        Assert.False(await viewModel.ImportAsync(path));
        Assert.Equal(Messages.ReadOnlyMode, viewModel.StatusMessage);
    }

    [Fact]
    public void DefaultExportFileName_FollowsThePattern() =>
        Assert.Matches(@"^spellbook-export-\d{8}-\d{6}\.csv$", SettingsViewModel.DefaultExportFileName);

    [Fact]
    public async Task RoundTrip_KeepsRecordCount()
    {
        await _repository.UpsertAsync([Entry(@"C:\a\1.txt"), Entry(@"C:\a\2.txt"), Entry(@"C:\a\3.txt")]);
        var path = Path.Combine(_directory, "round.csv");

        var viewModel = Create();
        Assert.True(await viewModel.ExportAsync(path));
        Assert.True(await viewModel.ImportAsync(path));

        Assert.Equal(3, await _repository.CountAsync());
    }

    public async Task DisposeAsync()
    {
        await _writeQueue.DisposeAsync();

        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(_registryKey, throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
        }

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or DirectoryNotFoundException or UnauthorizedAccessException)
        {
        }
    }
}
