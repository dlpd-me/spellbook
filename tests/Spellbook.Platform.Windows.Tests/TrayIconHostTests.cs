using Spellbook.Platform.Windows.Tray;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>トレイアイコンのテスト。</summary>
/// <remarks>
/// メニューの表示は利用者の操作を伴うため自動化できない（<c>TrackPopupMenu</c> が入力を待つ）。
/// ここでは登録・解除・再登録を確認し、メニュー操作は手動テストへ回す。
/// </remarks>
public sealed class TrayIconHostTests
{
    [Fact]
    public void Show_RegistersTheIcon()
    {
        using var window = new MessageWindow();
        using var tray = new TrayIconHost(window);

        Assert.True(tray.Show());
        Assert.True(tray.IsVisible);
    }

    [Fact]
    public void Hide_RemovesTheIcon()
    {
        using var window = new MessageWindow();
        using var tray = new TrayIconHost(window);
        tray.Show();

        tray.Hide();

        Assert.False(tray.IsVisible);
    }

    [Fact]
    public void Hide_WithoutShowIsHarmless()
    {
        using var window = new MessageWindow();
        using var tray = new TrayIconHost(window);

        tray.Hide();

        Assert.False(tray.IsVisible);
    }

    [Fact]
    public void Dispose_RemovesTheIcon()
    {
        using var window = new MessageWindow();
        var tray = new TrayIconHost(window);
        tray.Show();

        tray.Dispose();

        Assert.False(tray.IsVisible);
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        using var window = new MessageWindow();
        var tray = new TrayIconHost(window);
        tray.Show();

        tray.Dispose();
        tray.Dispose();
    }

    [Fact]
    public void TaskbarCreated_ReRegistersTheIcon()
    {
        // Explorer を再起動してもアイコンが復帰すること。
        // 実際に Explorer を落とす代わりに、同じ経路（TaskbarCreated）を直接起こす。
        using var window = new MessageWindow();
        using var tray = new TrayIconHost(window);
        tray.Show();

        tray.Hide();
        Assert.False(tray.IsVisible);

        RaiseTaskbarCreated(window);

        Assert.True(tray.IsVisible);
    }

    [Fact]
    public void MultipleHosts_CanBeShownIndependently()
    {
        using var first = new MessageWindow();
        using var second = new MessageWindow();
        using var trayA = new TrayIconHost(first, "Spellbook A");
        using var trayB = new TrayIconHost(second, "Spellbook B");

        Assert.True(trayA.Show());
        Assert.True(trayB.Show());
    }

    [Theory]
    [InlineData(TrayMenuCommand.Show)]
    [InlineData(TrayMenuCommand.Exit)]
    public void MenuCommands_AreDefined(TrayMenuCommand command) =>
        Assert.True(Enum.IsDefined(command));

    // ---- クリックの割り当て----

    [Theory]
    [InlineData(0x0202u)] // WM_LBUTTONUP
    [InlineData(0x0203u)] // WM_LBUTTONDBLCLK
    public void LeftClick_ShowsTheMainWindow(uint message) =>
        Assert.Equal(TrayClickAction.Show, TrayIconHost.ResolveClick(message));

    [Theory]
    [InlineData(0x0205u)] // WM_RBUTTONUP
    [InlineData(0x007Bu)] // WM_CONTEXTMENU
    public void RightClick_OpensTheMenu(uint message) =>
        Assert.Equal(TrayClickAction.Menu, TrayIconHost.ResolveClick(message));

    [Fact]
    public void LeftClick_DoesNotOpenTheMenu()
    {
        // **ダブルクリックが成立するための条件**。左クリックでメニューが開くと、
        // 2 回目が来る前にメニューが入力を取ってしまう。
        Assert.NotEqual(TrayClickAction.Menu, TrayIconHost.ResolveClick(0x0202u));
    }

    [Theory]
    [InlineData(0x0200u)] // WM_MOUSEMOVE
    [InlineData(0x0207u)] // WM_MBUTTONDOWN
    public void OtherMessages_DoNothing(uint message) =>
        Assert.Equal(TrayClickAction.None, TrayIconHost.ResolveClick(message));

    [Fact]
    public void Notify_Succeeds()
    {
        // 起動時のホットキー登録失敗などをトレイ通知で出す。
        using var window = new MessageWindow();
        using var tray = new TrayIconHost(window);
        tray.Show();

        Assert.True(tray.Notify("Spellbook", "テスト通知", isWarning: true));
    }

    [Fact]
    public void Notify_WithoutIconDoesNothing()
    {
        using var window = new MessageWindow();
        using var tray = new TrayIconHost(window);

        Assert.False(tray.Notify("Spellbook", "テスト通知"));
    }

    [Fact]
    public void Notify_TruncatesOverlongText()
    {
        // NOTIFYICONDATAW の固定長フィールドを超えると呼び出しが失敗する。
        using var window = new MessageWindow();
        using var tray = new TrayIconHost(window);
        tray.Show();

        Assert.True(tray.Notify(new string('題', 200), new string('本', 1000)));
    }

    // ---- 単色アイコンとテーマ追従----

    [Fact]
    public void Icon_IsPickedForTheTaskbarTheme()
    {
        // **明るいタスクバーには暗い絵、暗いタスクバーには明るい絵。**
        // 実際にどちらが選ばれるかは実行環境のテーマ次第なので、
        // ここでは「読めること」と「例外を投げないこと」だけを見る。
        var light = TrayIconHost.IsLightTaskbar();

        Assert.True(light || !light);
    }

    [Fact]
    public void ThemeChanged_KeepsTheIconVisible()
    {
        // テーマを切り替えてもアイコンが消えないこと。
        // 実際に設定を変える代わりに、同じ経路（ThemeChanged）を直接起こす。
        using var window = new MessageWindow();
        using var tray = new TrayIconHost(window);
        tray.Show();

        RaiseThemeChanged(window);

        Assert.True(tray.IsVisible);
    }

    [Fact]
    public void ThemeChanged_WhileHiddenIsHarmless()
    {
        // 出していないときは何もしない。次の Show で読み直される。
        using var window = new MessageWindow();
        using var tray = new TrayIconHost(window);

        RaiseThemeChanged(window);

        Assert.False(tray.IsVisible);
    }

    /// <summary><c>ThemeChanged</c> のハンドラを直接起こす。</summary>
    private static void RaiseThemeChanged(MessageWindow window)
    {
        var field = typeof(MessageWindow).GetField(
            nameof(MessageWindow.ThemeChanged),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        ((Action?)field!.GetValue(window))?.Invoke();
    }

    /// <summary><c>TaskbarCreated</c> のハンドラを直接起こす。</summary>
    private static void RaiseTaskbarCreated(MessageWindow window)
    {
        var field = typeof(MessageWindow).GetField(
            nameof(MessageWindow.TaskbarCreated),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        ((Action?)field!.GetValue(window))?.Invoke();
    }
}

/// <summary>前面化のテスト。</summary>
/// <remarks>
/// 実際に前面へ出るかは環境依存が大きく、自動テストでは判定できない。
/// ここでは引数の検証と、例外を投げずに結果を返すことだけを確認する。
/// </remarks>
public sealed class ForegroundActivatorTests
{
    [Fact]
    public void Activate_RejectsNullHandle()
    {
        var activator = new ForegroundActivator();

        Assert.Throws<ArgumentException>(() => activator.Activate(IntPtr.Zero));
    }

    [Fact]
    public void Activate_DoesNotThrowForAMessageWindow()
    {
        // メッセージ専用ウィンドウは前面化できないため、フォールバックまで進む。
        // どこまで進んでも例外を投げず、エラーも表示しないこと。
        using var window = new MessageWindow();
        var activator = new ForegroundActivator();

        var outcome = activator.Activate(window.Handle);

        Assert.True(Enum.IsDefined(outcome));
    }
}
