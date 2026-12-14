using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Spellbook.Platform.Windows.Interop;

namespace Spellbook.Platform.Windows;

/// <summary>トレイアイコンのコールバック（<c>WM_APP + 1</c>）の内容。</summary>
/// <param name="Message">下位ワードに入っていたマウスメッセージ。</param>
/// <param name="IconId">上位ワードに入っていたアイコン ID。</param>
public sealed record TrayCallbackEventArgs(uint Message, int IconId);

/// <summary>
/// メッセージ受信用の非表示ウィンドウ。
/// </summary>
/// <remarks>
/// <para>
/// **名前に反して「メッセージ専用ウィンドウ」（<c>HWND_MESSAGE</c> 親）ではない。**
/// 非表示のトップレベルウィンドウにしてある。<c>WM_SETTINGCHANGE</c>・
/// <c>TaskbarCreated</c>・<c>WM_POWERBROADCAST</c> はトップレベルウィンドウへのブロードキャストで届き、
/// メッセージ専用ウィンドウには届かない。
/// </para>
/// <para>
/// <c>WM_HOTKEY</c>（ホットキー）、<c>TaskbarCreated</c>（トレイアイコンの再登録）、
/// <c>WM_APP + 1</c>（トレイのコールバック）はいずれも HWND を必要とする。
/// 所有者を決めないと 3 つの用途が HWND を奪い合うため、**1 つ作って共有する**。
/// </para>
/// <para>
/// WinUI 3 のメインウィンドウの HWND は使わない。ウィンドウの生成が UI スレッドの
/// 初期化完了に依存し、起動直後のトレイ登録が遅れるため。
/// </para>
/// <para>
/// 専用の STA スレッドでメッセージループを回す。メイン画面が無い状態でも動く必要があるため。
/// ハンドラを UI スレッドへ渡すのは呼び出し側の責務（<c>DispatcherQueue.TryEnqueue</c>）。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class MessageWindow : IDisposable
{
    private readonly string _className = "SpellbookMessageWindow_" + Guid.NewGuid().ToString("N");
    private readonly ConcurrentQueue<Action> _pendingActions = new();
    private readonly TaskCompletionSource<IntPtr> _handleReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly Thread _thread;
    private readonly uint _taskbarCreatedMessage;

    // ウィンドウプロシージャは Win32 側から呼ばれる。GC に回収されないようフィールドで保持する。
    private readonly NativeMethods.WndProc _windowProcedure;

    private IntPtr _handle;
    private IntPtr _moduleHandle;
    private bool _sessionNotificationRegistered;
    private bool _disposed;

    public MessageWindow()
    {
        _windowProcedure = WindowProcedure;
        _taskbarCreatedMessage = NativeMethods.RegisterWindowMessage("TaskbarCreated");

        _thread = new Thread(RunMessageLoop)
        {
            IsBackground = true,
            Name = "Spellbook.MessageWindow",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();

        // ハンドルが出来るまで待つ。生成に失敗した場合はここで例外が投げ直される。
        Handle = _handleReady.Task.GetAwaiter().GetResult();
    }

    /// <summary>ウィンドウハンドル。</summary>
    public IntPtr Handle { get; }

    /// <summary><c>WM_HOTKEY</c> を受けた。引数は <c>RegisterHotKey</c> に渡した ID。</summary>
    public event Action<int>? HotKeyPressed;

    /// <summary>Explorer が再起動した。トレイアイコンを登録し直す。</summary>
    public event Action? TaskbarCreated;

    /// <summary>トレイアイコンからのコールバック。</summary>
    public event Action<TrayCallbackEventArgs>? TrayCallback;

    /// <summary>
    /// ライト／ダークテーマが切り替わった。
    /// </summary>
    /// <remarks>
    /// <c>WM_SETTINGCHANGE</c> は設定全般で飛んでくるので、**テーマのぶんだけを選り分ける。**
    /// 選り分けないと、地域や環境変数の変更のたびにアイコンを読み直すことになる。
    /// </remarks>
    public event Action? ThemeChanged;

    /// <summary>
    /// スリープ・休止から復帰した。
    /// </summary>
    /// <remarks>
    /// 停止中は <c>FileSystemWatcher</c> がイベントを取りこぼす。受け取った側は全件走査を検討する。
    /// </remarks>
    public event Action? PowerResumed;

    /// <summary>セッションのロックが解除された。</summary>
    public event Action? SessionUnlocked;

    /// <summary>
    /// メッセージスレッド上で処理を実行する。
    /// </summary>
    /// <remarks>
    /// <c>RegisterHotKey</c> / <c>UnregisterHotKey</c> は登録したスレッドからしか解除できないため、
    /// ホットキーの操作は必ずこれを通す。
    /// </remarks>
    public void Invoke(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (Environment.CurrentManagedThreadId == _thread.ManagedThreadId)
        {
            action();
            return;
        }

        using var completed = new ManualResetEventSlim(false);
        ExceptionDispatchInfoHolder holder = new();

        _pendingActions.Enqueue(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                holder.Exception = ex;
            }
            finally
            {
                completed.Set();
            }
        });

        if (!NativeMethods.PostMessage(Handle, NativeMethods.WM_RUN_ACTION, IntPtr.Zero, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "メッセージウィンドウへの通知に失敗しました。");
        }

        completed.Wait();

        if (holder.Exception is { } exception)
        {
            throw new InvalidOperationException("メッセージスレッド上の処理が失敗しました。", exception);
        }
    }

    /// <summary>メッセージスレッド上で処理を実行し、結果を返す。</summary>
    public T Invoke<T>(Func<T> function)
    {
        ArgumentNullException.ThrowIfNull(function);

        var result = default(T)!;

        // 波括弧を省くと代入式が値を返し、Action ではなく Func<T> に解決されて
        // この多重定義自身を呼び続けてしまう。必ず文形式にすること。
        Invoke(() => { result = function(); });

        return result;
    }

    private sealed class ExceptionDispatchInfoHolder
    {
        public Exception? Exception { get; set; }
    }

    private void RunMessageLoop()
    {
        try
        {
            CreateWindow();
        }
        catch (Exception ex)
        {
            _handleReady.TrySetException(ex);
            return;
        }

        _handleReady.TrySetResult(_handle);

        while (NativeMethods.GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
        {
            NativeMethods.TranslateMessage(ref message);
            NativeMethods.DispatchMessage(ref message);
        }

        NativeMethods.UnregisterClass(_className, _moduleHandle);
    }

    private void CreateWindow()
    {
        _moduleHandle = NativeMethods.GetModuleHandle(null);

        var classNamePointer = Marshal.StringToHGlobalUni(_className);
        try
        {
            var windowClass = new NativeMethods.WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_windowProcedure),
                hInstance = _moduleHandle,
                lpszClassName = classNamePointer,
            };

            if (NativeMethods.RegisterClassExW(ref windowClass) == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "ウィンドウクラスの登録に失敗しました。");
            }

            // **HWND_MESSAGE を親にしない。非表示のトップレベルウィンドウにする**。
            // メッセージ専用ウィンドウはブロードキャストを受け取らないので、WM_SETTINGCHANGE
            // （テーマの切り替え）も TaskbarCreated（Explorer の再起動）も届かなかった。
            // WS_VISIBLE を付けず ShowWindow も呼ばないので画面には出ない。WS_EX_TOOLWINDOW は
            // 万一表示されてもタスクバーと Alt+Tab に出さないための保険。
            _handle = NativeMethods.CreateWindowEx(
                NativeMethods.WS_EX_TOOLWINDOW, _className, "Spellbook", NativeMethods.WS_POPUP, 0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero, _moduleHandle, IntPtr.Zero);

            if (_handle == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "メッセージウィンドウの生成に失敗しました。");
            }

            // セッションの変化は申し込まないと届かない（電源の通知と違う点）。
            // 失敗しても常駐は続ける。ロック解除でのリカバリが効かなくなるだけで、
            // 監視エラー経由の復旧は残る。
            _sessionNotificationRegistered = NativeMethods.WTSRegisterSessionNotification(
                _handle, NativeMethods.NOTIFY_FOR_THIS_SESSION);
        }
        finally
        {
            Marshal.FreeHGlobal(classNamePointer);
        }
    }

    /// <summary><c>WM_SETTINGCHANGE</c> の <c>lParam</c> がテーマの切り替えを指しているか。</summary>
    /// <remarks>
    /// <c>lParam</c> は <c>null</c> のことがある（送り主が領域を指定しない場合）。
    /// **読む前に必ず確かめる。**
    /// </remarks>
    private static bool IsImmersiveColorSet(IntPtr lParam) =>
        lParam != IntPtr.Zero
        && string.Equals(
            Marshal.PtrToStringUni(lParam), "ImmersiveColorSet", StringComparison.Ordinal);

    private IntPtr WindowProcedure(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == _taskbarCreatedMessage)
        {
            TaskbarCreated?.Invoke();
            return IntPtr.Zero;
        }

        switch (msg)
        {
            case NativeMethods.WM_HOTKEY:
                HotKeyPressed?.Invoke((int)wParam);
                return IntPtr.Zero;

            case NativeMethods.WM_TRAY_CALLBACK:
                // lParam の下位ワードがマウスメッセージ、上位ワードがアイコン ID。
                TrayCallback?.Invoke(new TrayCallbackEventArgs(
                    (uint)(lParam.ToInt64() & 0xFFFF),
                    (int)((lParam.ToInt64() >> 16) & 0xFFFF)));
                return IntPtr.Zero;

            case NativeMethods.WM_SETTINGCHANGE:
                // lParam が "ImmersiveColorSet" のときだけテーマの切り替え。
                // 他の設定変更でも同じメッセージが来るので、ここで絞る。
                if (IsImmersiveColorSet(lParam))
                {
                    ThemeChanged?.Invoke();
                }

                return IntPtr.Zero;

            case NativeMethods.WM_POWERBROADCAST:
                // 利用者操作での復帰（RESUMESUSPEND）と、システム都合の復帰（RESUMEAUTOMATIC）の
                // 両方を拾う。後者は蓋を閉じたままの復帰などで来る。どちらでも監視は取りこぼしている。
                if ((int)wParam is NativeMethods.PBT_APMRESUMESUSPEND
                    or NativeMethods.PBT_APMRESUMEAUTOMATIC)
                {
                    PowerResumed?.Invoke();
                }

                // TRUE を返す。FALSE は「要求を拒否する」の意味を持つ通知があるため、既定に倣う。
                return new IntPtr(1);

            case NativeMethods.WM_WTSSESSION_CHANGE:
                if ((int)wParam == NativeMethods.WTS_SESSION_UNLOCK)
                {
                    SessionUnlocked?.Invoke();
                }

                return IntPtr.Zero;

            case NativeMethods.WM_RUN_ACTION:
                while (_pendingActions.TryDequeue(out var action))
                {
                    action();
                }

                return IntPtr.Zero;

            case NativeMethods.WM_DESTROY:
                // ここでループを終わらせる。GetMessage が 0 を返して RunMessageLoop を抜ける。
                NativeMethods.PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return NativeMethods.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_handle != IntPtr.Zero)
        {
            try
            {
                // 破棄はウィンドウを作ったスレッドから行う必要がある。
                // WM_DESTROY のハンドラが PostQuitMessage を呼び、メッセージループが終わる。
                Invoke(() =>
                {
                    if (_sessionNotificationRegistered)
                    {
                        // ウィンドウを壊す前に解除する。順序を逆にすると解除先が無くなる。
                        NativeMethods.WTSUnRegisterSessionNotification(_handle);
                        _sessionNotificationRegistered = false;
                    }

                    NativeMethods.DestroyWindow(_handle);
                });
            }
            catch (InvalidOperationException)
            {
                // 既にループが止まっている場合。後始末としては目的を果たしている。
            }
            catch (Win32Exception)
            {
            }
        }

        _disposed = true;
        _thread.Join(TimeSpan.FromSeconds(2));
    }
}
