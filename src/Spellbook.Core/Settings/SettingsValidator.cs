namespace Spellbook.Core.Settings;

/// <summary>補正した内容。利用者へ表示し、ログへ記録する。</summary>
/// <param name="Key">補正したキー。</param>
/// <param name="Reason">理由。</param>
public sealed record SettingsCorrection(string Key, string Reason);

/// <param name="Settings">補正後の設定。</param>
/// <param name="Corrections">補正した内容。空なら無補正。</param>
/// <param name="RequiresQuarantine">既存ファイルを <c>.bak</c> へ退避すべきか（未知の版）。</param>
public sealed record SettingsValidationResult(
    Settings Settings,
    IReadOnlyList<SettingsCorrection> Corrections,
    bool RequiresQuarantine);

/// <summary>
/// 設定の検証と補正。
/// </summary>
/// <remarks>
/// **設定の破損でアプリが起動できない状態にはしない。** 不正な値はそのキーだけ既定値へ戻す。
/// </remarks>
public static class SettingsValidator
{
    public const int MinRetentionDays = 0;
    public const int MaxRetentionDays = 365;

    public static SettingsValidationResult Validate(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var corrections = new List<SettingsCorrection>();

        // 未知の版は読み込まず、既定値で起動して既存ファイルを退避する。
        if (settings.Version != Settings.CurrentVersion)
        {
            return new SettingsValidationResult(
                Settings.Default,
                [
                    new SettingsCorrection(
                        "version",
                        $"未知の設定バージョン {settings.Version} のため、既定値で起動します。"),
                ],
                RequiresQuarantine: true);
        }

        var general = ValidateGeneral(settings.General, corrections);
        var hotkeys = ValidateHotkeys(settings.Hotkeys, corrections);
        var logging = ValidateLogging(settings.Logging, corrections);
        var window = ValidateWindow(settings.Window, corrections);

        return new SettingsValidationResult(
            settings with { General = general, Hotkeys = hotkeys, Logging = logging, Window = window },
            corrections,
            RequiresQuarantine: false);
    }

    private static HotkeySettings ValidateHotkeys(HotkeySettings hotkeys, List<SettingsCorrection> corrections)
    {
        var defaults = new HotkeySettings();
        var result = hotkeys;

        // グローバルは修飾キーを 1 つ以上含むこと。
        if (!HotKeyText.TryParse(hotkeys.Global, out var global) || !global.HasModifier)
        {
            corrections.Add(new SettingsCorrection(
                "hotkeys.global", "修飾キーを 1 つ以上含む必要があるため、既定値へ戻しました。"));
            result = result with { Global = defaults.Global };
        }

        // アプリ内の 4 キーは、解析できること・割当可能であること。
        foreach (var (name, value) in hotkeys.InAppEntries())
        {
            if (HotKeyText.TryParse(value, out var gesture)
                && HotKeyText.IsAssignableInApp(gesture)
                && !HotKeyText.ConflictsWithReserved(gesture))
            {
                continue;
            }

            corrections.Add(new SettingsCorrection(
                $"hotkeys.{ToCamelCase(name)}", "割り当てられないキーのため、既定値へ戻しました。"));
            result = ResetInApp(result, defaults, name);
        }

        // アプリ内どうしの重複は許さない。後から現れた側を既定値へ戻す。
        var seen = new Dictionary<KeyGesture, string>();
        foreach (var (name, value) in result.InAppEntries())
        {
            if (!HotKeyText.TryParse(value, out var gesture))
            {
                continue;
            }

            if (seen.TryGetValue(gesture, out var owner))
            {
                corrections.Add(new SettingsCorrection(
                    $"hotkeys.{ToCamelCase(name)}",
                    $"{ToCamelCase(owner)} と重複しているため、既定値へ戻しました。"));
                result = ResetInApp(result, defaults, name);
                continue;
            }

            seen[gesture] = name;
        }

        return result;
    }

    private static HotkeySettings ResetInApp(HotkeySettings current, HotkeySettings defaults, string name) =>
        name switch
        {
            nameof(HotkeySettings.OpenWithDefaultApp) => current with { OpenWithDefaultApp = defaults.OpenWithDefaultApp },
            nameof(HotkeySettings.OpenParentFolder) => current with { OpenParentFolder = defaults.OpenParentFolder },
            nameof(HotkeySettings.OpenSettings) => current with { OpenSettings = defaults.OpenSettings },
            nameof(HotkeySettings.CloseWindow) => current with { CloseWindow = defaults.CloseWindow },
            _ => current,
        };

    /// <summary>
    /// 全般。いまのところ列挙の <c>defaultMode</c> だけが検証の対象。
    /// </summary>
    /// <remarks>
    /// JSON 側でも定義に無い値は既定へ倒している（<c>SettingsJson.ReadEnum</c>）が、
    /// **設定を組み立てる経路は JSON だけではない**ので、<c>logging.level</c> と同じく
    /// ここでも見る。
    /// </remarks>
    private static GeneralSettings ValidateGeneral(GeneralSettings general, List<SettingsCorrection> corrections)
    {
        var defaults = new GeneralSettings();
        var result = general;

        if (!Enum.IsDefined(general.DefaultMode))
        {
            corrections.Add(new SettingsCorrection(
                "general.defaultMode",
                "既知のモードではないため、既定値へ補正しました。"));
            result = result with { DefaultMode = defaults.DefaultMode };
        }

        if (general.ResetTimerMinutes is < GeneralSettings.MinimumResetTimerMinutes
            or > GeneralSettings.MaximumResetTimerMinutes)
        {
            corrections.Add(new SettingsCorrection(
                "general.resetTimerMinutes",
                $"{GeneralSettings.MinimumResetTimerMinutes} 以上 "
                + $"{GeneralSettings.MaximumResetTimerMinutes} 以下である必要があるため、既定値へ補正しました。"));
            result = result with { ResetTimerMinutes = defaults.ResetTimerMinutes };
        }

        return result;
    }

    private static LoggingSettings ValidateLogging(LoggingSettings logging, List<SettingsCorrection> corrections)
    {
        var result = logging;

        if (!Enum.IsDefined(logging.Level))
        {
            corrections.Add(new SettingsCorrection("logging.level", "既知の水準ではないため、既定値へ補正しました。"));
            result = result with { Level = LogLevelSetting.Information };
        }

        if (logging.RetentionDays is < MinRetentionDays or > MaxRetentionDays)
        {
            corrections.Add(new SettingsCorrection(
                "logging.retentionDays",
                $"{MinRetentionDays} 以上 {MaxRetentionDays} 以下である必要があるため、既定値へ補正しました。"));
            result = result with { RetentionDays = new LoggingSettings().RetentionDays };
        }

        return result;
    }

    private static WindowSettings? ValidateWindow(WindowSettings? window, List<SettingsCorrection> corrections)
    {
        if (window is null)
        {
            return null;
        }

        var result = window;

        // 幅と高さは別々に見る。片方が小さいだけでもう片方まで既定値へ戻すと、
        // 利用者が意図して指定した値を黙って捨てることになる。
        if (window.Width < WindowSettings.MinimumWidth)
        {
            corrections.Add(new SettingsCorrection(
                "window.width",
                $"最小 {WindowSettings.MinimumWidth} を下回るため、既定値 {WindowSettings.DefaultWidth} へ補正しました。"));

            result = result with { Width = WindowSettings.DefaultWidth };
        }

        if (window.Height < WindowSettings.MinimumHeight)
        {
            corrections.Add(new SettingsCorrection(
                "window.height",
                $"最小 {WindowSettings.MinimumHeight} を下回るため、既定値 {WindowSettings.DefaultHeight} へ補正しました。"));

            result = result with { Height = WindowSettings.DefaultHeight };
        }

        return result;
    }

    private static string ToCamelCase(string name) =>
        name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
}
