using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace Spellbook.Platform.Windows.Startup;

/// <summary>
/// ログイン時起動の登録。
/// </summary>
/// <remarks>
/// <para>
/// <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c> に値名 <c>Spellbook</c> を登録する。
/// タスクスケジューラは管理者権限が必要になる場合があり、ZIP 配布の手軽さを損なうため使わない。
/// </para>
/// <para>
/// **レジストリを真値として扱う。** 設定ファイルの値ではなく、常にここを読んで状態を判断する。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class LoginStartupRegistration
{
    public const string DefaultKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public const string DefaultValueName = "Spellbook";

    /// <summary>ログイン時起動で渡す引数。メイン画面を表示せず常駐だけを行う。</summary>
    public const string BackgroundArgument = "--background";

    private readonly string _keyPath;
    private readonly string _valueName;
    private readonly ILogger _logger;

    public LoginStartupRegistration(
        string? keyPath = null,
        string? valueName = null,
        ILogger<LoginStartupRegistration>? logger = null)
    {
        _keyPath = keyPath ?? DefaultKeyPath;
        _valueName = valueName ?? DefaultValueName;
        _logger = logger ?? NullLogger<LoginStartupRegistration>.Instance;
    }

    /// <summary>登録されているか。レジストリを直接読む。</summary>
    public bool IsEnabled() => ReadValue() is not null;

    /// <summary>登録されている値。無ければ <c>null</c>。</summary>
    public string? ReadValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: false);
        return key?.GetValue(_valueName) as string;
    }

    /// <summary>登録する。既にある場合は上書きする。</summary>
    public bool Enable(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(_keyPath, writable: true);
            key.SetValue(_valueName, BuildValue(executablePath), RegistryValueKind.String);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            _logger.LogWarning(ex, "ログイン時起動の登録に失敗しました。");
            return false;
        }
    }

    /// <summary>登録を削除する。元から無い場合も成功として扱う。</summary>
    public bool Disable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: true);
            key?.DeleteValue(_valueName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            _logger.LogWarning(ex, "ログイン時起動の解除に失敗しました。");
            return false;
        }
    }

    /// <summary>
    /// 登録済みのパスが現在の実行ファイルと違えば登録し直す。
    /// </summary>
    /// <remarks>ZIP を別フォルダへ展開して更新した場合に追随するため、起動時に呼ぶ。</remarks>
    /// <returns>登録し直した場合は <c>true</c>。</returns>
    public bool SynchronizePath(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        var current = ReadValue();
        if (current is null)
        {
            // 無効化されている状態を勝手に有効化しない。
            return false;
        }

        var expected = BuildValue(executablePath);
        if (string.Equals(current, expected, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        _logger.LogInformation("ログイン時起動の登録パスを更新します: {Old} -> {New}", current, expected);
        return Enable(executablePath);
    }

    /// <summary>登録する値。<c>"&lt;フルパス&gt;" --background</c>。</summary>
    public static string BuildValue(string executablePath) =>
        $"\"{executablePath}\" {BackgroundArgument}";
}
