using Spellbook.Core.Settings;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>
/// 初回起動の確認ポップアップの表示判定。
/// </summary>
/// <remarks>
/// 表示そのものは <c>ContentDialog</c> のため手動確認。
/// ここでは「1 度だけ表示する」の判定だけを固定する。
/// 表示済みフラグの保存は <c>SettingsServiceTests</c> が担保している。
/// </remarks>
public sealed class FirstRunPromptTests
{
    [Fact]
    public void NotShownYet_ShowsThePrompt() =>
        Assert.True(FirstRunPrompt.ShouldShow(new Settings()));

    [Fact]
    public void AlreadyShown_DoesNotShowAgain()
    {
        var settings = new Settings
        {
            General = new GeneralSettings { FirstRunPromptShown = true },
        };

        Assert.False(FirstRunPrompt.ShouldShow(settings));
    }

    [Fact]
    public void AlreadyShown_DoesNotShowAgainEvenWhenDeclined()
    {
        // 「今はしない」を選んだ場合も以後は表示しない。
        var settings = new Settings
        {
            General = new GeneralSettings { LaunchAtLogin = false, FirstRunPromptShown = true },
        };

        Assert.False(FirstRunPrompt.ShouldShow(settings));
    }
}
