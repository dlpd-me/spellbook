using System.Text;
using Spellbook.Core.Settings;
using Spellbook.Platform.Windows.Settings;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>設定ファイルの読み書きのテスト。</summary>
public sealed class SettingsServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "spellbook-settings", Guid.NewGuid().ToString("N"));

    private SettingsService Create() =>
        new(Path.Combine(_directory, SettingsService.FileName));

    private string FilePath => Path.Combine(_directory, SettingsService.FileName);

    private string BackupPath => Path.Combine(_directory, SettingsService.BackupFileName);

    private void WriteRaw(string content)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, content, new UTF8Encoding(false));
    }

    [Fact]
    public void Load_MissingFileReturnsDefaults()
    {
        // 初回起動。firstRunPromptShown = false のまま既定値で始める。
        // window 節だけは初期生成のために既定値を持たせる。
        var result = Create().Load();

        Assert.Equal(Core.Settings.Settings.Default with { Window = new WindowSettings() }, result.Settings);
        Assert.False(result.Settings.General.FirstRunPromptShown);
        Assert.Empty(result.Corrections);
        Assert.Null(result.Quarantined);
    }

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var service = Create();
        var settings = Core.Settings.Settings.Default with
        {
            General = new GeneralSettings { LaunchAtLogin = false, FirstRunPromptShown = true },
            Logging = new LoggingSettings { Level = LogLevelSetting.Debug, RetentionDays = 14 },
        };

        Assert.True(service.Save(settings));

        var loaded = service.Load();

        // 初期生成では window 節が既定値で書かれる。それ以外は往復して一致する。
        Assert.Equal(settings with { Window = new WindowSettings() }, loaded.Settings);
        Assert.Empty(loaded.Corrections);
    }

    [Fact]
    public void Save_CreatesTheDirectory()
    {
        var service = Create();

        Assert.True(service.Save(Core.Settings.Settings.Default));
        Assert.True(File.Exists(FilePath));
    }

    [Fact]
    public void Save_WritesUtf8WithoutBom()
    {
        // UTF-8（BOM なし）。
        Create().Save(Core.Settings.Settings.Default);

        var bytes = File.ReadAllBytes(FilePath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
    }

    [Fact]
    public void Save_LeavesNoTemporaryFile()
    {
        // 一時ファイルへ書いてから File.Move で置換する。
        Create().Save(Core.Settings.Settings.Default);

        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void Save_WritesTheWindowSectionWhenCreatingTheFile()
    {
        // 初期生成のときだけ、既定値のひな型として書く。
        Create().Save(Core.Settings.Settings.Default);

        var json = File.ReadAllText(FilePath);

        Assert.Contains("\"window\"", json, StringComparison.Ordinal);
        Assert.Contains($"\"width\": {WindowSettings.DefaultWidth}", json, StringComparison.Ordinal);
        Assert.Contains($"\"height\": {WindowSettings.DefaultHeight}", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_MissingFileCarriesTheDefaultWindowSection()
    {
        // 初期生成の直後に節が消えないよう、読み込んだ設定にも既定値を持たせる。
        var loaded = Create().Load().Settings;

        Assert.NotNull(loaded.Window);
        Assert.Equal(WindowSettings.DefaultWidth, loaded.Window!.Width);
    }

    [Fact]
    public void SaveAfterInitialGeneration_KeepsTheWindowSection()
    {
        // 起動時の「読む → 無ければ書く → 続けて保存する」順で節が消えていた（実機で再現）。
        var service = Create();
        var loaded = service.Load().Settings;

        service.Save(loaded);
        service.Save(loaded with { General = loaded.General with { FirstRunPromptShown = true } });

        var json = File.ReadAllText(FilePath);

        Assert.Contains("\"window\"", json, StringComparison.Ordinal);
        Assert.Contains($"\"width\": {WindowSettings.DefaultWidth}", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_DoesNotRecreateTheWindowSectionAfterItWasRemoved()
    {
        // 節を手で削ったら、以後の保存で生え直さない。
        WriteRaw("""
            {
              "version": 1,
              "general": { "launchAtLogin": false }
            }
            """);

        var service = Create();
        service.Save(service.Load().Settings);

        Assert.DoesNotContain("\"window\"", File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_KeepsTheWindowSectionWrittenByHand()
    {
        // 手で書いた値を保存操作で捨てない。
        WriteRaw("""
            {
              "version": 1,
              "window": { "width": 900, "height": 700, "left": 100, "top": 50 }
            }
            """);

        var service = Create();
        var loaded = service.Load().Settings;
        service.Save(loaded with { General = loaded.General with { LaunchAtLogin = true } });

        var reloaded = service.Load().Settings;

        Assert.Equal(900, reloaded.Window!.Width);
        Assert.Equal(700, reloaded.Window.Height);
        Assert.Equal(100, reloaded.Window.Left);
        Assert.Equal(50, reloaded.Window.Top);
    }

    [Fact]
    public void Load_ReadsTheWindowSectionWrittenByHand()
    {
        // 利用者が手で追記した場合にのみ読む。
        WriteRaw("""
            {
              "version": 1,
              "window": { "width": 900, "height": 700, "left": 100, "top": 50 }
            }
            """);

        var settings = Create().Load().Settings;

        Assert.Equal(900, settings.Window!.Width);
        Assert.Equal(100, settings.Window.Left);
    }

    [Fact]
    public void Load_BrokenJsonQuarantinesAndFallsBack()
    {
        // 破損ファイルを settings.json.bak へ退避し、既定値で起動する。
        WriteRaw("{ this is not json");

        var result = Create().Load();

        Assert.Equal(Core.Settings.Settings.Default, result.Settings);
        Assert.Equal(BackupPath, result.Quarantined);
        Assert.True(File.Exists(BackupPath));
        Assert.NotEmpty(result.Corrections);
    }

    [Fact]
    public void Load_UnknownVersionQuarantinesAndFallsBack()
    {
        WriteRaw("""{ "version": 99, "general": { "launchAtLogin": false } }""");

        var result = Create().Load();

        Assert.Equal(Core.Settings.Settings.Default, result.Settings);
        Assert.Equal(BackupPath, result.Quarantined);
        Assert.Contains(result.Corrections, c => c.Key == "version");
    }

    [Fact]
    public void Load_MissingKeysGetDefaults()
    {
        WriteRaw("""{ "version": 1, "general": { "launchAtLogin": false } }""");

        var settings = Create().Load().Settings;

        Assert.False(settings.General.LaunchAtLogin);
        Assert.True(settings.General.FilesOnlyByDefault);
        Assert.Equal("Ctrl+Alt+Space", settings.Hotkeys.Global);
        Assert.Equal(7, settings.Logging.RetentionDays);
    }

    [Fact]
    public void Load_InvalidValuesAreCorrectedWithoutQuarantine()
    {
        WriteRaw("""
            {
              "version": 1,
              "hotkeys": { "global": "Space" },
              "logging": { "retentionDays": 9999 }
            }
            """);

        var result = Create().Load();

        Assert.Null(result.Quarantined);
        Assert.Equal("Ctrl+Alt+Space", result.Settings.Hotkeys.Global);
        Assert.Equal(7, result.Settings.Logging.RetentionDays);
        Assert.Equal(2, result.Corrections.Count);
    }

    [Fact]
    public void Save_OverwritesExistingFile()
    {
        var service = Create();
        service.Save(Core.Settings.Settings.Default);
        service.Save(Core.Settings.Settings.Default with
        {
            General = new GeneralSettings { FirstRunPromptShown = true },
        });

        Assert.True(service.Load().Settings.General.FirstRunPromptShown);
    }

    [Fact]
    public void DefaultDirectory_IsUnderLocalAppData()
    {
        // 配布フォルダには一切書き込まない。
        var expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Spellbook");

        Assert.Equal(expected, SettingsService.DefaultDirectory);
    }

    [Fact]
    public void SavedFile_IsHumanReadable()
    {
        Create().Save(Core.Settings.Settings.Default);
        var json = File.ReadAllText(FilePath);

        // 利用者が内容を確認・編集できること。
        Assert.Contains("\n", json, StringComparison.Ordinal);
        Assert.Contains("Ctrl+Alt+Space", json, StringComparison.Ordinal);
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
