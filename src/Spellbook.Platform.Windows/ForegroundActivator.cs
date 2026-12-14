using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Platform.Windows.Interop;

namespace Spellbook.Platform.Windows;

/// <summary>前面化がどこまで進んだか。</summary>
public enum ActivationOutcome
{
    /// <summary><c>SetForegroundWindow</c> で前面に出た。</summary>
    Foreground,

    /// <summary>最前面設定の一時適用で前面に出した。</summary>
    TopMostFallback,

    /// <summary>前面化できず、タスクバーの点滅に留めた。</summary>
    Flashed,
}

/// <summary>
/// メイン画面の前面化。
/// </summary>
/// <remarks>
/// <para>
/// <c>SetForegroundWindow</c> は環境によっては失敗する。失敗したときのフォールバックを
/// 順に試み、最後まで駄目でも**エラーは表示しない**。
/// </para>
/// <list type="number">
///   <item><description><c>SetForegroundWindow</c></description></item>
///   <item><description><c>TopMost</c> を一時的に立てて <c>SetWindowPos</c> で最前面へ移し、直後に解除</description></item>
///   <item><description>タスクバーの点滅（<c>FlashWindowEx</c>）</description></item>
/// </list>
/// <para>
/// 2 つ目のインスタンスからの要求では、**送信側が** <c>AllowSetForegroundWindow</c> を
/// 呼んで権利を譲っている（<see cref="SingleInstanceGuard"/>）。ホットキーとトレイの
/// クリックはユーザー入力起点のため、自プロセスに前面化の権利がある。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class ForegroundActivator
{
    private const int SW_SHOW = 5;
    private const int SW_RESTORE = 9;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);

    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private const uint FLASHW_ALL = 0x00000003;
    private const uint FLASHW_TIMERNOFG = 0x0000000C;

    private readonly ILogger _logger;

    public ForegroundActivator(ILogger<ForegroundActivator>? logger = null) =>
        _logger = logger ?? NullLogger<ForegroundActivator>.Instance;

    /// <summary>ウィンドウを表示して前面へ出す。</summary>
    public ActivationOutcome Activate(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero)
        {
            throw new ArgumentException("ウィンドウハンドルが無効です。", nameof(windowHandle));
        }

        // 最小化されている場合も考慮して復元してから表示する。
        NativeMethods.ShowWindow(windowHandle, SW_RESTORE);
        NativeMethods.ShowWindow(windowHandle, SW_SHOW);

        if (NativeMethods.SetForegroundWindow(windowHandle) && IsForeground(windowHandle))
        {
            return ActivationOutcome.Foreground;
        }

        _logger.LogDebug("SetForegroundWindow が効かなかったため、最前面設定を試みます。");

        // 一時的に最前面へ移して、直後に解除する。
        NativeMethods.SetWindowPos(windowHandle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        NativeMethods.SetWindowPos(windowHandle, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);

        if (IsForeground(windowHandle))
        {
            return ActivationOutcome.TopMostFallback;
        }

        _logger.LogDebug("前面化できなかったため、タスクバーの点滅に留めます。");
        Flash(windowHandle);

        return ActivationOutcome.Flashed;
    }

    private static bool IsForeground(IntPtr windowHandle) =>
        NativeMethods.GetForegroundWindow() == windowHandle;

    private static void Flash(IntPtr windowHandle)
    {
        var info = new NativeMethods.FLASHWINFO
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.FLASHWINFO>(),
            hwnd = windowHandle,
            dwFlags = FLASHW_ALL | FLASHW_TIMERNOFG,
            uCount = 3,
            dwTimeout = 0,
        };

        NativeMethods.FlashWindowEx(ref info);
    }
}
