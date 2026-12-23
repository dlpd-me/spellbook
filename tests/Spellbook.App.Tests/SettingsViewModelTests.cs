using Microsoft.Win32;
using Spellbook.App.ViewModels;
using Spellbook.Core.Settings;
using Spellbook.Platform.Windows.Settings;
using Spellbook.Platform.Windows.Startup;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>設定画面の状態のテスト。</summary>
public sealed class SettingsViewModelTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "spellbook-settings-vm", Guid.NewGuid().ToString("N"));

    private readonly string _registryKey = @"Software\SpellbookTests\" + Guid.NewGuid().ToString("N");

    private SettingsViewModel Create(Settings? settings = null) =>
        Create(new SettingsState(settings ?? Settings.Default));

    /// <summary>
    /// 現在値の入れ物を共有して作る。設定画面を閉じて開き直す場面を再現するために使う。
    /// </summary>
    private SettingsViewModel Create(SettingsState state) =>
        new(new SettingsService(Path.Combine(_directory, SettingsService.FileName)),
            new LoginStartupRegistration(_registryKey),
            state);

    /// <summary>ファイルへ実際に書かれた内容を読み直す。</summary>
    private Settings Reload() =>
        new SettingsService(Path.Combine(_directory, SettingsService.FileName)).Load().Settings;

    // ---- 全般 ----

    [Fact]
    public void FilesOnlyByDefault_IsSavedImmediately()
    {
        // 即時保存。OK / キャンセルは設けない。
        var viewModel = Create();

        viewModel.FilesOnlyByDefault = false;

        var reloaded = new SettingsService(Path.Combine(_directory, SettingsService.FileName)).Load();
        Assert.False(reloaded.Settings.General.FilesOnlyByDefault);
    }

    [Fact]
    public void SearchFullPath_IsSavedImmediately()
    {
        // 既定は true。外した状態がファイルに残ること。
        var viewModel = Create();

        viewModel.SearchFullPath = false;

        Assert.False(Reload().General.SearchFullPath);
    }

    [Fact]
    public void KeepSearchTextOnReopen_IsSavedImmediately()
    {
        // 既定は false。
        var viewModel = Create();

        viewModel.KeepSearchTextOnReopen = true;

        Assert.True(Reload().General.KeepSearchTextOnReopen);
    }

    [Fact]
    public void ClearSearchTextWithEscape_IsSavedImmediately()
    {
        // 既定は false。
        var viewModel = Create();

        viewModel.ClearSearchTextWithEscape = true;

        Assert.True(Reload().General.ClearSearchTextWithEscape);
    }

    [Theory]
    [InlineData(AppMode.Apps)]
    [InlineData(AppMode.Favorites)]
    public void DefaultMode_IsSavedImmediately(AppMode mode)
    {
        // 既定は Recent Files。
        var viewModel = Create();
        Assert.Equal(AppMode.RecentFiles, viewModel.DefaultMode);

        viewModel.DefaultMode = mode;

        Assert.Equal(mode, Reload().General.DefaultMode);
    }

    [Fact]
    public void ResetTimer_IsSavedImmediately()
    {
        // 既定はオフ・1 分。
        var viewModel = Create();
        Assert.False(viewModel.ResetTimerEnabled);
        Assert.Equal(1, viewModel.ResetTimerMinutes);

        viewModel.ResetTimerEnabled = true;
        viewModel.ResetTimerMinutes = 3;

        var reloaded = Reload().General;
        Assert.True(reloaded.ResetTimerEnabled);
        Assert.Equal(3, reloaded.ResetTimerMinutes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void ResetTimerMinutes_RejectsValuesOutsideTheRange(int minutes)
    {
        // 画面のプルダウンで縛っているが、**ここでも止める。**
        var viewModel = Create();

        viewModel.ResetTimerMinutes = minutes;

        Assert.Equal(1, viewModel.ResetTimerMinutes);
    }

    [Fact]
    public void ReopeningTheScreen_ShowsTheLatestValues()
    {
        // 設定画面を閉じて開き直したとき、起動時の値へ戻らないこと。
        var state = new SettingsState(Settings.Default);

        Create(state).KeepSearchTextOnReopen = true;

        Assert.True(Create(state).KeepSearchTextOnReopen);
    }

    [Fact]
    public void ReopeningTheScreen_DoesNotDiscardEarlierChanges()
    {
        // 開き直した画面での変更が、直前の変更を巻き戻さないこと。
        // 入れ物を共有しないと、2 つ目の変更が起動時の値ごと保存され 1 つ目が消える。
        var state = new SettingsState(Settings.Default);

        Create(state).KeepSearchTextOnReopen = true;
        Create(state).ClearSearchTextWithEscape = true;

        var reloaded = Reload();
        Assert.True(reloaded.General.KeepSearchTextOnReopen);
        Assert.True(reloaded.General.ClearSearchTextWithEscape);
    }

    [Fact]
    public void LaunchAtLogin_WritesTheRegistry()
    {
        // 実体はレジストリ。
        var viewModel = Create(Settings.Default with
        {
            General = new GeneralSettings { LaunchAtLogin = false },
        });

        viewModel.LaunchAtLogin = true;

        Assert.True(new LoginStartupRegistration(_registryKey).IsEnabled());
        Assert.True(viewModel.LaunchAtLogin);
    }

    [Fact]
    public void LaunchAtLogin_DisablingRemovesTheRegistryValue()
    {
        var registration = new LoginStartupRegistration(_registryKey);
        registration.Enable(@"C:\Apps\Spellbook.exe");

        var viewModel = Create(Settings.Default with
        {
            General = new GeneralSettings { LaunchAtLogin = true },
        });

        viewModel.LaunchAtLogin = false;

        Assert.False(registration.IsEnabled());
    }

    [Fact]
    public void RegistryIsTheSourceOfTruthOnOpen()
    {
        // 設定ファイルが true でもレジストリが空なら false に合わせる。
        var viewModel = Create(Settings.Default with
        {
            General = new GeneralSettings { LaunchAtLogin = true },
        });

        Assert.False(viewModel.LaunchAtLogin);
    }

    // ---- グローバルショートカット----

    [Fact]
    public void SetGlobalHotkey_AcceptsAValidCombination()
    {
        var viewModel = Create();

        var result = viewModel.SetGlobalHotkey("Ctrl+Shift+F9");

        Assert.True(result.Accepted);
        Assert.Equal("Ctrl+Shift+F9", viewModel.GlobalHotkey);
    }

    [Theory]
    [InlineData("Space")]     // 修飾キーなし
    [InlineData("Win+A")]     // Win 単独の修飾
    [InlineData("nonsense")]
    public void SetGlobalHotkey_RejectsInvalidCombinations(string text)
    {
        var viewModel = Create();

        var result = viewModel.SetGlobalHotkey(text);

        Assert.False(result.Accepted);
        Assert.NotNull(result.Reason);

        // 直前の設定が残ること。
        Assert.Equal("Ctrl+Alt+Space", viewModel.GlobalHotkey);
    }

    [Fact]
    public void ResetGlobalHotkey_RestoresTheDefault()
    {
        var viewModel = Create();
        viewModel.SetGlobalHotkey("Ctrl+Shift+F9");

        viewModel.ResetGlobalHotkeyToDefault();

        Assert.Equal("Ctrl+Alt+Space", viewModel.GlobalHotkey);
    }

    // ---- アプリ内ショートカット----

    [Theory]
    [InlineData("Ctrl+O")]
    [InlineData("F5")]
    // Enter / Escape / ファンクションキーは修飾キーなしで割当可。
    // ただし Enter と Escape は既定で他の操作に割り当て済みなので、ここでは使わない。
    [InlineData("F7")]
    [InlineData("Ctrl+Shift+P")]
    public void SetInAppHotkey_AcceptsAssignableKeys(string text)
    {
        var viewModel = Create();

        var result = viewModel.SetInAppHotkey(nameof(HotkeySettings.OpenSettings), text);

        Assert.True(result.Accepted, result.Reason);
    }

    [Theory]
    [InlineData("A")]        // 単独の文字キー
    [InlineData("Number1")]  // 単独の数字キー
    [InlineData("Comma")]    // 単独の記号キー
    public void SetInAppHotkey_RejectsBareCharacterKeys(string text)
    {
        // 検索欄の入力と衝突するため。
        var viewModel = Create();

        var result = viewModel.SetInAppHotkey(nameof(HotkeySettings.OpenSettings), text);

        Assert.False(result.Accepted);
        Assert.Contains("修飾キー", result.Reason!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Up")]
    [InlineData("Down")]
    [InlineData("Tab")]
    [InlineData("Alt+F4")]
    public void SetInAppHotkey_RejectsReservedGestures(string text)
    {
        var viewModel = Create();

        var result = viewModel.SetInAppHotkey(nameof(HotkeySettings.CloseWindow), text);

        Assert.False(result.Accepted);
        Assert.Contains("変更できない操作", result.Reason!, StringComparison.Ordinal);
    }

    [Fact]
    public void SetInAppHotkey_RejectsDuplicates()
    {
        // アプリ内どうしで重複不可。重複している操作名を表示する。
        var viewModel = Create();

        var result = viewModel.SetInAppHotkey(nameof(HotkeySettings.OpenSettings), "Enter");

        Assert.False(result.Accepted);
        Assert.Contains("既定のアプリで開く", result.Reason!, StringComparison.Ordinal);
    }

    [Fact]
    public void SetInAppHotkey_SameKeyForItselfIsAccepted()
    {
        var viewModel = Create();

        Assert.True(viewModel.SetInAppHotkey(nameof(HotkeySettings.OpenWithDefaultApp), "Enter").Accepted);
    }

    [Fact]
    public void SetInAppHotkey_RejectsUnknownOperation()
    {
        var viewModel = Create();

        Assert.False(viewModel.SetInAppHotkey("MoveSelectionUp", "Ctrl+K").Accepted);
    }

    [Fact]
    public void SetInAppHotkey_NotifiesListeners()
    {
        // 変更時はイベントで ViewModel へ通知して即時反映する。
        var viewModel = Create();
        HotkeySettings? notified = null;
        viewModel.HotkeysChanged += h => notified = h;

        viewModel.SetInAppHotkey(nameof(HotkeySettings.OpenSettings), "F2");

        Assert.NotNull(notified);
        Assert.Equal("F2", notified.OpenSettings);
    }

    [Fact]
    public void SetInAppHotkey_IsSavedImmediately()
    {
        var viewModel = Create();
        viewModel.SetInAppHotkey(nameof(HotkeySettings.OpenSettings), "F2");

        var reloaded = new SettingsService(Path.Combine(_directory, SettingsService.FileName)).Load();
        Assert.Equal("F2", reloaded.Settings.Hotkeys.OpenSettings);
    }

    [Fact]
    public void DisplayNames_CoverTheFourChangeableOperations()
    {
        // 変更できるのはこの 4 つ。
        foreach (var (name, _) in new HotkeySettings().InAppEntries())
        {
            Assert.NotEqual(name, SettingsViewModel.DisplayNameOf(name));
        }
    }

    [Fact]
    public void VersionText_IsNotEmpty() =>
        Assert.False(string.IsNullOrWhiteSpace(SettingsViewModel.VersionText));

    // ---- バージョン情報----

    [Theory]
    [InlineData("0.1.8", "abcdef0123456789abcdef0123456789abcdef01", "0.1.8 (abcdef0)")]
    [InlineData("0.1.8", null, "0.1.8")]
    [InlineData("0.1.8", "", "0.1.8")]
    [InlineData("0.1.8+abcdef0123456789abcdef0123456789abcdef01", "abcdef0123456789abcdef0123456789abcdef01", "0.1.8 (abcdef0)")]
    [InlineData("0.1.8+abcdef0123456789abcdef0123456789abcdef01", null, "0.1.8")]
    [InlineData(null, "abc", "0.0.0 (abc)")]
    [InlineData(null, null, "0.0.0")]
    public void FormatVersion_ShowsVersionAndShortRevision(string? informational, string? revision, string expected) =>
        Assert.Equal(expected, SettingsViewModel.FormatVersion(informational, revision));

    [Fact]
    public void InformationalVersion_HasNoSourceRevision()
    {
        // 詳細タブの「製品バージョン」に出る値。ハッシュが付くと「0.1.8+<40 桁>」になる。
        var informational = typeof(SettingsViewModel).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .Single().InformationalVersion;

        Assert.DoesNotContain("+", informational, StringComparison.Ordinal);
    }

    [Fact]
    public void SourceRevision_IsEmbeddedOnCi()
    {
        // git の無い場所（ソースの ZIP など）では入らないので、CI のときだけ確かめる。
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            return;
        }

        var revision = typeof(SettingsViewModel).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .Single(a => a.Key == "SourceRevisionId").Value;

        Assert.Equal(40, revision?.Length);
    }

    [Fact]
    public void CopyrightIsSet_AndProductHasNoArchitectureWithoutRid()
    {
        // 詳細タブの「著作権」と「製品名」。テストは RID なしでビルドするので、製品名に動作環境は付かない。
        var assembly = typeof(SettingsViewModel).Assembly;
        var product = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyProductAttribute), false)
            .OfType<System.Reflection.AssemblyProductAttribute>().Single().Product;
        var copyright = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyCopyrightAttribute), false)
            .OfType<System.Reflection.AssemblyCopyrightAttribute>().Single().Copyright;

        Assert.Equal("Spellbook", product);
        Assert.Contains("dlpd.me", copyright, StringComparison.Ordinal);
    }

    // ---- 画面の配色----

    [Fact]
    public void Theme_DefaultsToSystem() =>
        // 設定を足す前の唯一の振る舞い。触らない限り今までと同じに見える。
        Assert.Equal(AppTheme.System, Create().Theme);

    [Fact]
    public void Theme_IsSavedImmediately()
    {
        var viewModel = Create();

        viewModel.Theme = AppTheme.Dark;

        Assert.Equal(AppTheme.Dark, Reload().General.Theme);
    }

    [Fact]
    public void Theme_RoundTripsThroughTheFile()
    {
        // **名前で保存する。**数値だと並びを変えたときに既存の設定の意味が変わる。
        var viewModel = Create();
        viewModel.Theme = AppTheme.Light;

        var json = File.ReadAllText(Path.Combine(_directory, SettingsService.FileName));

        Assert.Contains("\"theme\": \"Light\"", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AppTheme.TokyoNightLight, "TokyoNightLight")]
    [InlineData(AppTheme.TokyoNightDark, "TokyoNightDark")]
    [InlineData(AppTheme.GitHubLight, "GitHubLight")]
    [InlineData(AppTheme.GitHubDark, "GitHubDark")]
    [InlineData(AppTheme.VSCodeLight, "VSCodeLight")]
    [InlineData(AppTheme.VSCodeDark, "VSCodeDark")]
    [InlineData(AppTheme.Spellbook, "Spellbook")]
    public void Theme_AddedThemesRoundTripByName(AppTheme theme, string name)
    {
        // 追加のテーマも名前で保存し、読み直せる。
        var viewModel = Create();
        viewModel.Theme = theme;

        var json = File.ReadAllText(Path.Combine(_directory, SettingsService.FileName));

        Assert.Contains($"\"theme\": \"{name}\"", json, StringComparison.Ordinal);
        Assert.Equal(theme, Reload().General.Theme);
    }

    // ---- 設定のバックアップと復元----

    [Fact]
    public void Backup_WritesTheCurrentValuesNotTheFile()
    {
        var viewModel = Create();
        viewModel.Theme = AppTheme.Dark;
        viewModel.DefaultMode = AppMode.Favorites;

        var path = Path.Combine(_directory, "backup.json");
        Assert.True(viewModel.BackupSettings(path));

        Assert.True(SettingsJson.TryDeserialize(File.ReadAllText(path), out var written));
        Assert.Equal(AppTheme.Dark, written.General.Theme);
        Assert.Equal(AppMode.Favorites, written.General.DefaultMode);
    }

    [Fact]
    public void Restore_AppliesTheBackedUpValues()
    {
        var source = Create();
        source.Theme = AppTheme.Dark;
        source.ClearSearchTextWithEscape = true;

        var path = Path.Combine(_directory, "backup.json");
        source.BackupSettings(path);

        // 別の状態から戻す。
        var target = Create(new SettingsState(Settings.Default));
        Assert.True(target.RestoreSettings(path));

        Assert.Equal(AppTheme.Dark, target.Theme);
        Assert.True(target.ClearSearchTextWithEscape);
    }

    [Fact]
    public void Restore_KeepsValuesThatBelongToThisMachine()
    {
        // **ウィンドウの位置と初回ポップアップは引き継がない**。
        // 別の画面構成の機体で取ったバックアップを当てると、ウィンドウが画面の外へ出る。
        var source = Create();
        source.Theme = AppTheme.Dark;

        var path = Path.Combine(_directory, "backup.json");
        source.BackupSettings(path);

        var current = Settings.Default with
        {
            Window = new WindowSettings { Left = 100, Top = 200 },
            General = Settings.Default.General with { FirstRunPromptShown = true },
        };

        var target = Create(new SettingsState(current));
        Assert.True(target.RestoreSettings(path));

        Assert.Equal(100, target.Settings.Window?.Left);
        Assert.Equal(200, target.Settings.Window?.Top);
        Assert.True(target.Settings.General.FirstRunPromptShown);
        Assert.Equal(AppTheme.Dark, target.Theme);
    }

    [Fact]
    public void Restore_ChangesNothingWhenTheFileIsNotJson()
    {
        var viewModel = Create();
        viewModel.Theme = AppTheme.Dark;

        var path = Path.Combine(_directory, "broken.json");
        Directory.CreateDirectory(_directory);
        File.WriteAllText(path, "これは JSON ではない");

        Assert.False(viewModel.RestoreSettings(path));
        Assert.Equal(AppTheme.Dark, viewModel.Theme);
        Assert.Equal(Messages.SettingsRestoreRejected, viewModel.StatusMessage);
    }

    [Fact]
    public void Restore_ReportsAMissingFileWithoutChangingAnything()
    {
        var viewModel = Create();
        viewModel.Theme = AppTheme.Dark;

        Assert.False(viewModel.RestoreSettings(Path.Combine(_directory, "no-such-file.json")));
        Assert.Equal(AppTheme.Dark, viewModel.Theme);
    }

    public void Dispose()

    {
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
