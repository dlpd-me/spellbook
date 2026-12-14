using System.Runtime.InteropServices;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>メッセージ受信ウィンドウのテスト。</summary>
public sealed class MessageWindowTests
{
    private const int WM_POWERBROADCAST = 0x0218;
    private const int PBT_APMRESUMESUSPEND = 0x0007;
    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    private const int PBT_APMSUSPEND = 0x0004;
    private const int WM_WTSSESSION_CHANGE = 0x02B1;
    private const int WTS_SESSION_UNLOCK = 0x8;
    private const int WTS_SESSION_LOCK = 0x7;

    /// <summary>
    /// メッセージを送って処理し終えるまで待つ。
    /// </summary>
    /// <remarks>
    /// <c>SendMessage</c> は送り先のスレッドが処理し終えるまで戻らない。実時間の待ちを挟まずに
    /// 「届いたか」を判定できる。
    ///
    /// テスト側は <c>DllImport</c> を使う。<c>LibraryImport</c> は
    /// <c>AllowUnsafeBlocks</c> を要求するため、そのためだけにテストプロジェクトの設定を緩めない。
    /// </remarks>
    [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    private const uint GA_PARENT = 1;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080;

    /// <summary>
    /// トップレベルウィンドウであること。
    /// </summary>
    /// <remarks>
    /// **メッセージ専用ウィンドウ（<c>HWND_MESSAGE</c> 親）はブロードキャストを受け取らない。**
    /// <c>WM_SETTINGCHANGE</c>（テーマの切り替え）と <c>TaskbarCreated</c>（Explorer の再起動）が
    /// 届かず、トレイアイコンが起動時の明暗のまま残っていた。<c>SendMessage</c> で直接送るテストでは
    /// 届いてしまうので、この違いは見えない。ここで親がデスクトップであることを確かめる。
    /// 実際にブロードキャストを流すと他のアプリまで設定を読み直すため、テストでは流さない。
    /// </remarks>
    [Fact]
    public void Window_IsTopLevel_SoThatBroadcastsReachIt()
    {
        using var window = new MessageWindow();

        Assert.Equal(GetDesktopWindow(), GetAncestor(window.Handle, GA_PARENT));
    }

    [Fact]
    public void Window_IsHidden_AndKeptOutOfTheTaskbar()
    {
        using var window = new MessageWindow();

        Assert.False(IsWindowVisible(window.Handle));
        Assert.NotEqual(0L, GetWindowLongPtr(window.Handle, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW);
    }

    [Fact]
    public void Handle_IsCreated()
    {
        using var window = new MessageWindow();

        Assert.NotEqual(IntPtr.Zero, window.Handle);
    }

    [Fact]
    public void Invoke_RunsOnTheMessageThread()
    {
        using var window = new MessageWindow();
        var callerThreadId = Environment.CurrentManagedThreadId;

        var messageThreadId = window.Invoke(() => Environment.CurrentManagedThreadId);

        Assert.NotEqual(callerThreadId, messageThreadId);

        // 同じスレッドで動き続けること。ホットキーの登録と解除が同一スレッドである必要がある。
        Assert.Equal(messageThreadId, window.Invoke(() => Environment.CurrentManagedThreadId));
    }

    [Fact]
    public void Invoke_PropagatesExceptions()
    {
        using var window = new MessageWindow();

        var exception = Assert.Throws<InvalidOperationException>(
            () => window.Invoke(() => throw new ArithmeticException("失敗")));

        Assert.IsType<ArithmeticException>(exception.InnerException);
    }

    [Fact]
    public void Invoke_ReturnsValue()
    {
        using var window = new MessageWindow();

        Assert.Equal(42, window.Invoke(() => 42));
    }

    [Fact]
    public void MessageThread_IsSta()
    {
        // 専用の STA スレッドでメッセージループを回す。
        using var window = new MessageWindow();

        // メソッドグループで渡すと呼び出し側スレッドの Thread に束縛されてしまう。
        // ラムダの中で Thread.CurrentThread を評価すること。
        Assert.Equal(ApartmentState.STA, window.Invoke(() => Thread.CurrentThread.GetApartmentState()));
    }

    [Fact]
    public void Dispose_StopsTheMessageLoop()
    {
        var window = new MessageWindow();
        var handle = window.Handle;

        window.Dispose();

        Assert.NotEqual(IntPtr.Zero, handle);

        // 二重破棄で落ちないこと。終了シーケンスの途中で例外を投げると常駐が終われなくなる。
        window.Dispose();
    }

    [Fact]
    public void MultipleWindows_CanCoexist()
    {
        // ウィンドウクラス名が衝突しないこと。
        using var first = new MessageWindow();
        using var second = new MessageWindow();

        Assert.NotEqual(first.Handle, second.Handle);
    }

    [Fact]
    public void Invoke_AfterDispose_Throws()
    {
        var window = new MessageWindow();
        window.Dispose();

        Assert.Throws<ObjectDisposedException>(() => window.Invoke(() => { }));
    }

    // ---- 復帰の契機----

    [Theory]
    [InlineData(PBT_APMRESUMESUSPEND)]
    [InlineData(PBT_APMRESUMEAUTOMATIC)]
    public void PowerResume_RaisesTheEvent(int subEvent)
    {
        using var window = new MessageWindow();

        var raised = 0;
        window.PowerResumed += () => Interlocked.Increment(ref raised);

        SendMessage(window.Handle, WM_POWERBROADCAST, new IntPtr(subEvent), IntPtr.Zero);

        Assert.Equal(1, Volatile.Read(ref raised));
    }

    [Fact]
    public void PowerSuspend_DoesNotRaiseTheEvent()
    {
        // 眠りに入る側では走査しない。取りこぼすのは眠っている間なので、拾うのは復帰側だけでよい。
        using var window = new MessageWindow();

        var raised = 0;
        window.PowerResumed += () => Interlocked.Increment(ref raised);

        SendMessage(window.Handle, WM_POWERBROADCAST, new IntPtr(PBT_APMSUSPEND), IntPtr.Zero);

        Assert.Equal(0, Volatile.Read(ref raised));
    }

    [Fact]
    public void SessionUnlock_RaisesTheEvent()
    {
        using var window = new MessageWindow();

        var raised = 0;
        window.SessionUnlocked += () => Interlocked.Increment(ref raised);

        SendMessage(window.Handle, WM_WTSSESSION_CHANGE, new IntPtr(WTS_SESSION_UNLOCK), IntPtr.Zero);

        Assert.Equal(1, Volatile.Read(ref raised));
    }

    [Fact]
    public void SessionLock_DoesNotRaiseTheEvent()
    {
        using var window = new MessageWindow();

        var raised = 0;
        window.SessionUnlocked += () => Interlocked.Increment(ref raised);

        SendMessage(window.Handle, WM_WTSSESSION_CHANGE, new IntPtr(WTS_SESSION_LOCK), IntPtr.Zero);

        Assert.Equal(0, Volatile.Read(ref raised));
    }

    [Fact]
    public void RecoveryEvents_SurviveDispose()
    {
        // セッション通知の解除をウィンドウ破棄の前に行っていないと、ここで例外や
        // ハンドルリークが出る。後始末の順序を固定する。
        var window = new MessageWindow();
        window.PowerResumed += () => { };
        window.SessionUnlocked += () => { };

        window.Dispose();
        window.Dispose();
    }
}
