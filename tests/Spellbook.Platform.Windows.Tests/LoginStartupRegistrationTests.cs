using Microsoft.Win32;
using Spellbook.Platform.Windows.Startup;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>ログイン時起動のテスト。</summary>
/// <remarks>
/// 実在の <c>Run</c> キーは汚さない。テスト専用のキーを作って使い、後始末で消す。
/// </remarks>
public sealed class LoginStartupRegistrationTests : IDisposable
{
    private readonly string _keyPath = @"Software\SpellbookTests\" + Guid.NewGuid().ToString("N");

    private LoginStartupRegistration Create() => new(_keyPath);

    [Fact]
    public void Default_IsNotEnabled() => Assert.False(Create().IsEnabled());

    [Fact]
    public void Enable_AddsValue()
    {
        var registration = Create();

        Assert.True(registration.Enable(@"C:\Apps\Spellbook\Spellbook.exe"));
        Assert.True(registration.IsEnabled());
        Assert.Equal(@"""C:\Apps\Spellbook\Spellbook.exe"" --background", registration.ReadValue());
    }

    [Fact]
    public void Disable_RemovesValue()
    {
        var registration = Create();
        registration.Enable(@"C:\Apps\Spellbook\Spellbook.exe");

        Assert.True(registration.Disable());
        Assert.False(registration.IsEnabled());
        Assert.Null(registration.ReadValue());
    }

    [Fact]
    public void Disable_WhenAbsentSucceeds() => Assert.True(Create().Disable());

    [Fact]
    public void EnableTwice_OverwritesValue()
    {
        var registration = Create();

        registration.Enable(@"C:\Old\Spellbook.exe");
        registration.Enable(@"C:\New\Spellbook.exe");

        Assert.Equal(@"""C:\New\Spellbook.exe"" --background", registration.ReadValue());
    }

    [Fact]
    public void BuildValue_QuotesPathAndAddsBackgroundArgument()
    {
        // 値は "<フルパス>" --background。空白を含むパスでも壊れないこと。
        Assert.Equal(
            @"""C:\Program Files\Spellbook\Spellbook.exe"" --background",
            LoginStartupRegistration.BuildValue(@"C:\Program Files\Spellbook\Spellbook.exe"));
    }

    [Fact]
    public void SynchronizePath_UpdatesWhenPathChanged()
    {
        // ZIP を別フォルダへ展開して更新した場合に追随する。
        var registration = Create();
        registration.Enable(@"C:\Old\Spellbook.exe");

        Assert.True(registration.SynchronizePath(@"C:\New\Spellbook.exe"));
        Assert.Equal(@"""C:\New\Spellbook.exe"" --background", registration.ReadValue());
    }

    [Fact]
    public void SynchronizePath_DoesNothingWhenPathMatches()
    {
        var registration = Create();
        registration.Enable(@"C:\Apps\Spellbook.exe");

        Assert.False(registration.SynchronizePath(@"C:\Apps\Spellbook.exe"));
    }

    [Fact]
    public void SynchronizePath_DoesNotEnableWhenDisabled()
    {
        // 無効化されている状態を勝手に有効化しない。
        var registration = Create();

        Assert.False(registration.SynchronizePath(@"C:\Apps\Spellbook.exe"));
        Assert.False(registration.IsEnabled());
    }

    [Fact]
    public void RegistryIsTheSourceOfTruth()
    {
        // 設定ファイルではなくレジストリの実状態を読む。
        var registration = Create();
        registration.Enable(@"C:\Apps\Spellbook.exe");

        // 外部から値を消しても、次の読み取りで無効と分かること。
        using (var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: true))
        {
            key!.DeleteValue(LoginStartupRegistration.DefaultValueName);
        }

        Assert.False(registration.IsEnabled());
    }

    [Fact]
    public void DefaultKeyPath_IsTheRunKey() =>
        Assert.Equal(@"Software\Microsoft\Windows\CurrentVersion\Run", LoginStartupRegistration.DefaultKeyPath);

    public void Dispose()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
        }
    }
}
