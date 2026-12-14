using Spellbook.Core.Settings;
using Xunit;

namespace Spellbook.Core.Tests.Settings;

/// <summary>設定の JSON 変換と検証のテスト。</summary>
public sealed class SettingsTests
{
    // ---- 表記----

    [Theory]
    [InlineData("Ctrl+Alt+Space", KeyModifiers.Control | KeyModifiers.Alt, 0x20u)]
    [InlineData("Enter", KeyModifiers.None, 0x0Du)]
    [InlineData("Ctrl+Enter", KeyModifiers.Control, 0x0Du)]
    [InlineData("Ctrl+Comma", KeyModifiers.Control, 0xBCu)]
    [InlineData("Escape", KeyModifiers.None, 0x1Bu)]
    [InlineData("Ctrl+Shift+F5", KeyModifiers.Control | KeyModifiers.Shift, 0x74u)]
    [InlineData("Win+Number1", KeyModifiers.Win, 0x31u)]
    public void HotKeyText_Parses(string text, KeyModifiers modifiers, uint key)
    {
        Assert.True(HotKeyText.TryParse(text, out var gesture));
        Assert.Equal(modifiers, gesture.Modifiers);
        Assert.Equal(key, gesture.VirtualKey);
    }

    [Theory]
    [InlineData("Ctrl+Alt+Space")]
    [InlineData("Enter")]
    [InlineData("Ctrl+Comma")]
    [InlineData("Ctrl+Alt+Shift+Win+A")]
    public void HotKeyText_RoundTrips(string text)
    {
        Assert.True(HotKeyText.TryParse(text, out var gesture));
        Assert.Equal(text, HotKeyText.Format(gesture));
    }

    [Fact]
    public void HotKeyText_FormatsModifiersInDefinedOrder()
    {
        // Ctrl / Alt / Shift / Win の順。
        Assert.True(HotKeyText.TryParse("Win+Shift+Alt+Ctrl+A", out var gesture));
        Assert.Equal("Ctrl+Alt+Shift+Win+A", HotKeyText.Format(gesture));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Unknown")]
    [InlineData("A+B")]
    [InlineData("Ctrl")]
    public void HotKeyText_RejectsInvalid(string? text) =>
        Assert.False(HotKeyText.TryParse(text, out _));

    [Fact]
    public void HotKeyText_IsCaseInsensitive()
    {
        Assert.True(HotKeyText.TryParse("ctrl+alt+space", out var lower));
        Assert.True(HotKeyText.TryParse("CTRL+ALT+SPACE", out var upper));
        Assert.Equal(lower, upper);
    }

    // ---- アプリ内の割当規則----

    [Theory]
    [InlineData("Enter", true)]
    [InlineData("Escape", true)]
    [InlineData("F1", true)]
    [InlineData("F12", true)]
    [InlineData("Ctrl+Enter", true)]
    [InlineData("Ctrl+Comma", true)]
    [InlineData("A", false)]          // 単独の文字キー
    [InlineData("Number1", false)]    // 単独の数字キー
    [InlineData("Comma", false)]      // 単独の記号キー
    [InlineData("Space", false)]
    public void IsAssignableInApp(string text, bool expected)
    {
        Assert.True(HotKeyText.TryParse(text, out var gesture));
        Assert.Equal(expected, HotKeyText.IsAssignableInApp(gesture));
    }

    [Theory]
    [InlineData("Up")]
    [InlineData("Down")]
    [InlineData("Tab")]
    [InlineData("Alt+F4")]
    public void ReservedGestures_AreDetected(string text)
    {
        Assert.True(HotKeyText.TryParse(text, out var gesture));
        Assert.True(HotKeyText.ConflictsWithReserved(gesture));
    }

    // ---- JSON----

    [Fact]
    public void Serialize_ProducesCamelCaseSchema()
    {
        var json = SettingsJson.Serialize(Core.Settings.Settings.Default);

        Assert.Contains("\"version\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"launchAtLogin\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"filesOnlyByDefault\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"searchFullPath\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"keepSearchTextOnReopen\": false", json, StringComparison.Ordinal);
        Assert.Contains("\"clearSearchTextWithEscape\": false", json, StringComparison.Ordinal);
        Assert.Contains("\"global\": \"Ctrl+Alt+Space\"", json, StringComparison.Ordinal);
        Assert.Contains("\"level\": \"Information\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_DoesNotCreateTheWindowSection()
    {
        // アプリケーションはこの節を自分から作らない（初期生成は SettingsService の役目）。
        Assert.DoesNotContain(
            "\"window\"",
            SettingsJson.Serialize(Core.Settings.Settings.Default),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_KeepsTheWindowSectionWhenLoaded()
    {
        // 手で書かれた値は保存操作で消さない。
        var settings = Core.Settings.Settings.Default with { Window = new WindowSettings { Width = 900 } };

        var json = SettingsJson.Serialize(settings);

        Assert.Contains("\"window\"", json, StringComparison.Ordinal);
        Assert.Contains("\"width\": 900", json, StringComparison.Ordinal);
    }

    [Fact]
    public void RoundTrip_PreservesValues()
    {
        var settings = Core.Settings.Settings.Default with
        {
            General = new GeneralSettings { LaunchAtLogin = false, FirstRunPromptShown = true },
            Hotkeys = new HotkeySettings { Global = "Ctrl+Shift+F9" },
            Logging = new LoggingSettings { Level = LogLevelSetting.Debug, RetentionDays = 30 },

            // **書き出しているのに読み戻していない節を作らない。**お気に入りで実際に落ちていた。
            // 書き出しはソース生成なので節を足すと自動で出るが、読みは手で足す必要がある。
            FolderPanel = new FolderPanelSettings { ShowHiddenItems = true, KeepLocation = false },
            Favorites = new FavoriteSettings { MatchTagsWithoutHash = true },
        } with
        {
            General = new GeneralSettings
            {
                LaunchAtLogin = false,
                FirstRunPromptShown = true,
                DefaultMode = AppMode.Favorites,
                ResetTimerEnabled = true,
                ResetTimerMinutes = 4,
            },
        };

        Assert.True(SettingsJson.TryDeserialize(SettingsJson.Serialize(settings), out var restored));
        Assert.Equal(settings with { Window = null }, restored);
    }

    [Fact]
    public void Deserialize_ReadsTheWindowSectionWhenPresent()
    {
        // 利用者が手で追記した場合にのみ読む。
        const string json =
            """
            { "version": 1, "window": { "width": 900, "height": 700, "left": 10, "top": 20 } }
            """;

        Assert.True(SettingsJson.TryDeserialize(json, out var settings));
        Assert.Equal(900, settings.Window!.Width);
        Assert.Equal(10, settings.Window.Left);
    }

    [Fact]
    public void Deserialize_MissingKeysGetDefaults()
    {
        // 欠落キーのみ既定値を適用する。
        const string json = """{ "version": 1, "general": { "launchAtLogin": false } }""";

        Assert.True(SettingsJson.TryDeserialize(json, out var settings));
        Assert.False(settings.General.LaunchAtLogin);
        Assert.True(settings.General.FilesOnlyByDefault);

        // 2026-08-18 に足した 3 つ。既存の settings.json には無いので既定値が入る。
        Assert.True(settings.General.SearchFullPath);
        Assert.False(settings.General.KeepSearchTextOnReopen);
        Assert.False(settings.General.ClearSearchTextWithEscape);
        Assert.Equal("Ctrl+Alt+Space", settings.Hotkeys.Global);
        Assert.Equal(7, settings.Logging.RetentionDays);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{ \"version\": ")]
    [InlineData("")]
    public void Deserialize_RejectsBrokenJson(string json) =>
        Assert.False(SettingsJson.TryDeserialize(json, out _));

    [Fact]
    public void Deserialize_WrongTypeFallsBackForThatKeyOnly()
    {
        // 破損・欠落時の扱い。型が不正な値は**そのキーだけ**既定値を適用する。
        // ファイル全体を捨てるのは JSON として解析できない場合に限る。
        const string json =
            """
            {
              "version": "one",
              "general": { "launchAtLogin": "yes", "firstRunPromptShown": true },
              "logging": { "retentionDays": "many" }
            }
            """;

        Assert.True(SettingsJson.TryDeserialize(json, out var settings));

        Assert.Equal(Core.Settings.Settings.CurrentVersion, settings.Version);
        Assert.True(settings.General.LaunchAtLogin);
        Assert.Equal(7, settings.Logging.RetentionDays);

        // 型が正しいキーはそのまま読まれること。
        Assert.True(settings.General.FirstRunPromptShown);
    }

    [Fact]
    public void Deserialize_RejectsNonObjectRoot() =>
        Assert.False(SettingsJson.TryDeserialize("[1, 2, 3]", out _));

    [Fact]
    public void Serialize_DoesNotEscapePlusInShortcuts()
    {
        // 利用者が読んで編集できることが前提のファイル。
        // 既定のエンコーダだと "Ctrl+Alt+Space" になって読めない。
        var json = SettingsJson.Serialize(Core.Settings.Settings.Default);

        Assert.Contains("Ctrl+Alt+Space", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u002B", json, StringComparison.Ordinal);
    }

    // ---- 検証----

    [Fact]
    public void Validate_DefaultsAreValid()
    {
        var result = SettingsValidator.Validate(Core.Settings.Settings.Default);

        Assert.Empty(result.Corrections);
        Assert.False(result.RequiresQuarantine);
    }

    [Fact]
    public void Validate_UnknownVersionFallsBackAndQuarantines()
    {
        var result = SettingsValidator.Validate(Core.Settings.Settings.Default with { Version = 99 });

        Assert.True(result.RequiresQuarantine);
        Assert.Equal(Core.Settings.Settings.Default, result.Settings);
        Assert.Contains(result.Corrections, c => c.Key == "version");
    }

    [Theory]
    [InlineData("Space")]      // 修飾キーなし
    [InlineData("garbage")]
    [InlineData("")]
    public void Validate_GlobalHotkeyRequiresModifier(string value)
    {
        var settings = Core.Settings.Settings.Default with
        {
            Hotkeys = new HotkeySettings { Global = value },
        };

        var result = SettingsValidator.Validate(settings);

        Assert.Equal("Ctrl+Alt+Space", result.Settings.Hotkeys.Global);
        Assert.Contains(result.Corrections, c => c.Key == "hotkeys.global");
    }

    [Fact]
    public void Validate_InAppHotkeyMustBeAssignable()
    {
        // 単独の文字キーは検索欄の入力と衝突する。
        var settings = Core.Settings.Settings.Default with
        {
            Hotkeys = new HotkeySettings { OpenSettings = "A" },
        };

        var result = SettingsValidator.Validate(settings);

        Assert.Equal("Ctrl+Comma", result.Settings.Hotkeys.OpenSettings);
        Assert.Contains(result.Corrections, c => c.Key == "hotkeys.openSettings");
    }

    [Fact]
    public void Validate_InAppHotkeyCannotClashWithReserved()
    {
        var settings = Core.Settings.Settings.Default with
        {
            Hotkeys = new HotkeySettings { CloseWindow = "Tab" },
        };

        var result = SettingsValidator.Validate(settings);

        Assert.Equal("Escape", result.Settings.Hotkeys.CloseWindow);
    }

    [Fact]
    public void Validate_DuplicateInAppHotkeysAreReset()
    {
        var settings = Core.Settings.Settings.Default with
        {
            Hotkeys = new HotkeySettings { OpenParentFolder = "Enter" },
        };

        var result = SettingsValidator.Validate(settings);

        // 先に現れた openWithDefaultApp が Enter を保ち、後から重なった側が既定へ戻る。
        Assert.Equal("Enter", result.Settings.Hotkeys.OpenWithDefaultApp);
        Assert.Equal("Ctrl+Enter", result.Settings.Hotkeys.OpenParentFolder);
        Assert.Contains(result.Corrections, c => c.Key == "hotkeys.openParentFolder");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(366)]
    public void Validate_RetentionDaysOutOfRangeIsCorrected(int days)
    {
        var settings = Core.Settings.Settings.Default with
        {
            Logging = new LoggingSettings { RetentionDays = days },
        };

        var result = SettingsValidator.Validate(settings);

        Assert.Equal(7, result.Settings.Logging.RetentionDays);
        Assert.Contains(result.Corrections, c => c.Key == "logging.retentionDays");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(365)]
    public void Validate_RetentionDaysBoundariesAreAccepted(int days)
    {
        var settings = Core.Settings.Settings.Default with
        {
            Logging = new LoggingSettings { RetentionDays = days },
        };

        Assert.Equal(days, SettingsValidator.Validate(settings).Settings.Logging.RetentionDays);
    }

    [Fact]
    public void Validate_TooSmallWindowIsCorrected()
    {
        var settings = Core.Settings.Settings.Default with
        {
            Window = new WindowSettings { Width = 100, Height = 100 },
        };

        var result = SettingsValidator.Validate(settings);

        Assert.Equal(WindowSettings.DefaultWidth, result.Settings.Window!.Width);
        Assert.Equal(WindowSettings.DefaultHeight, result.Settings.Window.Height);
        Assert.Contains(result.Corrections, c => c.Key == "window.width");
        Assert.Contains(result.Corrections, c => c.Key == "window.height");
    }

    [Fact]
    public void Validate_CorrectsWindowWidthAndHeightIndependently()
    {
        // 片方だけが小さいときに、もう片方の指定まで捨てない。
        var settings = Core.Settings.Settings.Default with
        {
            Window = new WindowSettings { Width = 1200, Height = 100 },
        };

        var result = SettingsValidator.Validate(settings);

        Assert.Equal(1200, result.Settings.Window!.Width);
        Assert.Equal(WindowSettings.DefaultHeight, result.Settings.Window.Height);
        Assert.DoesNotContain(result.Corrections, c => c.Key == "window.width");
        Assert.Contains(result.Corrections, c => c.Key == "window.height");
    }

    [Fact]
    public void Validate_CorrectsOnlyTheOffendingKey()
    {
        // 不正な値はそのキーだけ既定値へ戻す。
        var settings = Core.Settings.Settings.Default with
        {
            General = new GeneralSettings { LaunchAtLogin = false },
            Hotkeys = new HotkeySettings { Global = "Space" },
        };

        var result = SettingsValidator.Validate(settings);

        Assert.False(result.Settings.General.LaunchAtLogin);
        Assert.Equal("Ctrl+Alt+Space", result.Settings.Hotkeys.Global);
    }

    // ---- 既定モード----

    [Fact]
    public void DefaultMode_DefaultsToRecentFiles()
    {
        Assert.Equal(AppMode.RecentFiles, Core.Settings.Settings.Default.General.DefaultMode);
    }

    [Theory]
    [InlineData(AppMode.Apps)]
    [InlineData(AppMode.Favorites)]
    public void DefaultMode_RoundTripsAsAString(AppMode mode)
    {
        var settings = Core.Settings.Settings.Default with
        {
            General = new GeneralSettings { DefaultMode = mode },
        };

        var json = SettingsJson.Serialize(settings);

        // **数値ではなく名前で書き出す。**並びを変えても値が化けないため（AppMode の注記）。
        Assert.Contains($"\"defaultMode\": \"{mode}\"", json, StringComparison.Ordinal);

        Assert.True(SettingsJson.TryDeserialize(json, out var restored));
        Assert.Equal(mode, restored.General.DefaultMode);
    }

    [Theory]
    [InlineData("\"Nonsense\"")]
    [InlineData("7")]
    [InlineData("true")]
    public void DefaultMode_FallsBackWhenTheValueIsNotAKnownMode(string value)
    {
        // 破損・欠落時の扱い。そのキーだけ既定値へ倒す。
        var json = $$"""{ "version": 1, "general": { "defaultMode": {{value}} } }""";

        Assert.True(SettingsJson.TryDeserialize(json, out var settings));
        Assert.Equal(AppMode.RecentFiles, settings.General.DefaultMode);
    }

    // ---- 初期化タイマー----

    [Fact]
    public void ResetTimer_DefaultsToOffWithOneMinute()
    {
        var general = Core.Settings.Settings.Default.General;

        Assert.False(general.ResetTimerEnabled);
        Assert.Equal(1, general.ResetTimerMinutes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(-1)]
    public void Validate_CorrectsAnOutOfRangeResetTimer(int minutes)
    {
        var settings = Core.Settings.Settings.Default with
        {
            General = new GeneralSettings { ResetTimerMinutes = minutes },
        };

        var result = SettingsValidator.Validate(settings);

        Assert.Equal(1, result.Settings.General.ResetTimerMinutes);
        Assert.Contains(result.Corrections, c => c.Key == "general.resetTimerMinutes");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void Validate_KeepsAResetTimerInRange(int minutes)
    {
        var settings = Core.Settings.Settings.Default with
        {
            General = new GeneralSettings { ResetTimerMinutes = minutes },
        };

        var result = SettingsValidator.Validate(settings);

        Assert.Equal(minutes, result.Settings.General.ResetTimerMinutes);
        Assert.DoesNotContain(result.Corrections, c => c.Key == "general.resetTimerMinutes");
    }

    [Fact]
    public void Validate_CorrectsAnUnknownDefaultMode()
    {
        // JSON 以外の経路で入った値もここで止める（logging.level と同じ扱い）。
        var settings = Core.Settings.Settings.Default with
        {
            General = new GeneralSettings { DefaultMode = (AppMode)99 },
        };

        var result = SettingsValidator.Validate(settings);

        Assert.Equal(AppMode.RecentFiles, result.Settings.General.DefaultMode);
        Assert.Contains(result.Corrections, c => c.Key == "general.defaultMode");
    }
}
