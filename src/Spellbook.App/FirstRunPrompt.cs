using System.Runtime.Versioning;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Spellbook.Core.Settings;
using Spellbook.Platform.Windows.Settings;
using Spellbook.Platform.Windows.Startup;

namespace Spellbook.App;

/// <summary>
/// 初回起動の確認ポップアップ。
/// </summary>
/// <remarks>
/// <para>
/// 1 度だけ表示し、表示済みかどうかは設定ファイルに記録する。
/// 既定のボタンは「有効にする」。後から設定画面で変更できる旨を文面に含める。
/// </para>
/// <para>
/// 登録に失敗した場合は理由を表示し、設定は無効のままとする。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public static class FirstRunPrompt
{
    /// <summary>表示すべきか。</summary>
    public static bool ShouldShow(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return !settings.General.FirstRunPromptShown;
    }

    /// <summary>
    /// ポップアップを表示し、選択に応じてログイン時起動を登録する。
    /// </summary>
    /// <returns>更新後の設定。表示済みフラグは必ず立つ。</returns>
    public static async Task<Settings> ShowAsync(
        XamlRoot xamlRoot,
        Settings settings,
        LoginStartupRegistration startup,
        SettingsService settingsService)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(startup);
        ArgumentNullException.ThrowIfNull(settingsService);

        var body = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "Windows へのログイン時に Spellbook を起動しますか。\n\n"
                + "常駐して最近使ったファイルの変更を追いかけるため、ログイン時の起動をおすすめします。\n"
                + "この設定は後から設定画面（Ctrl+,）で変更できます。",
        };

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Spellbook",
            Content = body,
            PrimaryButtonText = "有効にする",
            CloseButtonText = "今はしない",

            // 既定のボタンは「有効にする」。
            DefaultButton = ContentDialogButton.Primary,
        };

        var result = await dialog.ShowAsync();
        var enabled = false;

        if (result == ContentDialogResult.Primary)
        {
            enabled = startup.Enable(Environment.ProcessPath ?? string.Empty);
            if (!enabled)
            {
                // 登録に失敗したら理由を表示し、設定は無効のままとする。
                await ShowFailureAsync(xamlRoot);
            }
        }

        // 「今はしない」を選んでも以後は表示しない。
        var updated = settings with
        {
            General = settings.General with { LaunchAtLogin = enabled, FirstRunPromptShown = true },
        };

        settingsService.Save(updated);
        return updated;
    }

    private static async Task ShowFailureAsync(XamlRoot xamlRoot)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Spellbook",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"{Messages.LaunchAtLoginFailed}\n\n設定画面（Ctrl+,）から後で有効にできます。",
            },
            CloseButtonText = "閉じる",
        };

        await dialog.ShowAsync();
    }
}
