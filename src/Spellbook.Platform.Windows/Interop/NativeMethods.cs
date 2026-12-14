using System.Runtime.InteropServices;

namespace Spellbook.Platform.Windows.Interop;

/// <summary>Win32 API の宣言。</summary>
/// <remarks>
/// <c>LibraryImport</c>（ソース生成）を使う。<c>DllImport</c> と違いマーシャリングのコードが
/// 生成されるため、AOT でも動き、実行時のスタブ生成が要らない。
/// </remarks>
internal static partial class NativeMethods
{
    internal const int WM_DESTROY = 0x0002;
    internal const int WM_CLOSE = 0x0010;
    internal const int WM_HOTKEY = 0x0312;
    internal const int WM_APP = 0x8000;

    /// <summary>電源状態の変化。</summary>
    internal const int WM_POWERBROADCAST = 0x0218;

    /// <summary>
    /// システム設定が変わった。**テーマの切り替えもここで届く**。
    /// </summary>
    /// <remarks>
    /// ライト／ダークの切り替えでは <c>lParam</c> が <c>"ImmersiveColorSet"</c> になる。
    /// 文字列で判別するしかない（専用のメッセージが無い）。
    /// </remarks>
    internal const int WM_SETTINGCHANGE = 0x001A;

    /// <summary>スリープ・休止からの復帰。利用者操作による復帰。</summary>
    internal const int PBT_APMRESUMESUSPEND = 0x0007;

    /// <summary>スリープ・休止からの復帰。システム都合の復帰（利用者不在でも来る）。</summary>
    internal const int PBT_APMRESUMEAUTOMATIC = 0x0012;

    /// <summary>セッション状態の変化。<c>WTSRegisterSessionNotification</c> が要る。</summary>
    internal const int WM_WTSSESSION_CHANGE = 0x02B1;

    /// <summary>セッションのロック解除。</summary>
    internal const int WTS_SESSION_UNLOCK = 0x8;

    /// <summary>自セッションの変化だけを受け取る。</summary>
    internal const int NOTIFY_FOR_THIS_SESSION = 0;

    /// <summary>トレイアイコンからのコールバック。</summary>
    internal const int WM_TRAY_CALLBACK = WM_APP + 1;

    /// <summary>メッセージスレッドで処理を実行させるための独自メッセージ。</summary>
    internal const int WM_RUN_ACTION = WM_APP + 2;

    /// <summary>
    /// 枠も表示も持たないトップレベルウィンドウの様式。<see cref="MessageWindow"/> が使う。
    /// </summary>
    internal const uint WS_POPUP = 0x80000000;

    /// <summary>タスクバーと Alt+Tab に出さない拡張様式。</summary>
    internal const uint WS_EX_TOOLWINDOW = 0x00000080;

    [StructLayout(LayoutKind.Sequential)]
    internal struct MSG
    {
        internal IntPtr hwnd;
        internal uint message;
        internal IntPtr wParam;
        internal IntPtr lParam;
        internal uint time;
        internal int ptX;
        internal int ptY;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WNDCLASSEXW
    {
        internal uint cbSize;
        internal uint style;
        internal IntPtr lpfnWndProc;
        internal int cbClsExtra;
        internal int cbWndExtra;
        internal IntPtr hInstance;
        internal IntPtr hIcon;
        internal IntPtr hCursor;
        internal IntPtr hbrBackground;
        internal IntPtr lpszMenuName;
        internal IntPtr lpszClassName;
        internal IntPtr hIconSm;
    }

    internal delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [LibraryImport("user32.dll", EntryPoint = "UnregisterClassW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool UnregisterClass(string lpClassName, IntPtr hInstance);

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial IntPtr CreateWindowEx(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyWindow(IntPtr hWnd);

    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")]
    internal static partial IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", EntryPoint = "GetMessageW", SetLastError = true)]
    internal static partial int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [LibraryImport("user32.dll", EntryPoint = "TranslateMessage")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool TranslateMessage(ref MSG lpMsg);

    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")]
    internal static partial IntPtr DispatchMessage(ref MSG lpMsg);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial uint RegisterWindowMessage(string lpString);

    [LibraryImport("user32.dll")]
    internal static partial void PostQuitMessage(int nExitCode);

    /// <summary>
    /// セッションの状態変化（ロック・ロック解除など）の通知を申し込む。
    /// </summary>
    /// <remarks>
    /// 申し込まないと <c>WM_WTSSESSION_CHANGE</c> は届かない。<c>WM_POWERBROADCAST</c> と違い、
    /// 既定では配信されない点に注意する。解除は <see cref="WTSUnRegisterSessionNotification"/>。
    /// </remarks>
    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WTSRegisterSessionNotification(IntPtr hWnd, uint dwFlags);

    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WTSUnRegisterSessionNotification(IntPtr hWnd);

    /// <summary>
    /// 呼び出し元プロセスが持つ前面化の権利を、指定したプロセスへ譲る。
    /// </summary>
    /// <remarks>
    /// 自プロセスを前面化したいときに自分で呼んでも意味がない。
    /// 2 つ目のインスタンスが既存プロセスへ譲るために使う。
    /// </remarks>
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AllowSetForegroundWindow(int dwProcessId);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetForegroundWindow(IntPtr hWnd);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [StructLayout(LayoutKind.Sequential)]
    internal struct FLASHWINFO
    {
        internal uint cbSize;
        internal IntPtr hwnd;
        internal uint dwFlags;
        internal uint uCount;
        internal uint dwTimeout;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool FlashWindowEx(ref FLASHWINFO pwfi);

    [LibraryImport("user32.dll")]
    internal static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool UnregisterHotKey(IntPtr hWnd, int id);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial IntPtr GetModuleHandle(string? lpModuleName);
}
