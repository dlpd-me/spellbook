using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Platform.Windows.Interop;

namespace Spellbook.Platform.Windows.Tray;

/// <summary>
/// トレイアイコンを押したときに起こすこと。
/// </summary>
/// <remarks>
/// **判定を <see cref="TrayIconHost.ResolveClick"/> へ切り出してある。**メニューの表示は
/// <c>TrackPopupMenu</c> が入力を待つため自動テストできないが、
/// 「どのボタンで何が起きるか」だけならここを叩いて確かめられる。
/// </remarks>
internal enum TrayClickAction
{
    /// <summary>何もしない。</summary>
    None,

    /// <summary>メイン画面を表示する。</summary>
    Show,

    /// <summary>メニューを出す。</summary>
    Menu,
}

/// <summary>トレイメニューの項目。</summary>
public enum TrayMenuCommand
{
    None = 0,

    /// <summary>「起動」。メイン画面を表示する。</summary>
    Show = 1,

    /// <summary>「終了」。プロセス終了の唯一の導線。</summary>
    Exit = 2,

    /// <summary>
    /// 「設定」。設定画面を開く。
    /// </summary>
    /// <remarks>
    /// **番号は末尾に足す。**`AppendMenu` へ渡す識別子でもあり、途中へ挿すと
    /// 並びと番号の対応が変わる。
    /// </remarks>
    Settings = 3,
}

/// <summary>
/// トレイアイコンとメニュー。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="MessageWindow"/> の HWND を使う。コールバックは <c>WM_APP + 1</c>。
/// **左クリックとダブルクリックはメイン画面、右クリックはメニュー**。
/// </para>
/// <para>
/// Explorer が再起動すると通知領域のアイコンは消える。<c>TaskbarCreated</c> を受けて
/// 登録し直すことで復帰させる。
/// </para>
/// <para>
/// <c>Shell_NotifyIcon</c> とメニューの操作はウィンドウを持つスレッドから行う必要があるため、
/// すべて <see cref="MessageWindow.Invoke(Action)"/> を通す。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class TrayIconHost : IDisposable
{
    /// <summary>アイコンの ID。1 プロセスに 1 つしか置かないため固定でよい。</summary>
    private const uint IconId = 1;

    private readonly MessageWindow _messageWindow;
    private readonly string _tooltip;
    private readonly ILogger _logger;

    private IntPtr _icon;
    private bool _added;
    private bool _disposed;

    public TrayIconHost(
        MessageWindow messageWindow,
        string tooltip = "Spellbook",
        ILogger<TrayIconHost>? logger = null)
    {
        _messageWindow = messageWindow ?? throw new ArgumentNullException(nameof(messageWindow));
        _tooltip = tooltip;
        _logger = logger ?? NullLogger<TrayIconHost>.Instance;

        _messageWindow.TrayCallback += OnTrayCallback;
        _messageWindow.ThemeChanged += OnThemeChanged;
        _messageWindow.TaskbarCreated += OnTaskbarCreated;
    }

    /// <summary>メニューが選ばれた。</summary>
    public event Action<TrayMenuCommand>? CommandInvoked;

    public bool IsVisible => _added;

    /// <summary>アイコンを表示する。プロセス起動時に呼び、終了まで出したままにする。</summary>
    public bool Show()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return _messageWindow.Invoke(() =>
        {
            // 再登録（TaskbarCreated）で呼び直されるため、古いハンドルを取り残さない。
            ReleaseIcon();
            _icon = LoadApplicationIcon();

            var data = BuildData();
            if (!TrayNativeMethods.Shell_NotifyIcon(TrayNativeMethods.NIM_ADD, ref data))
            {
                _logger.LogWarning("トレイアイコンの登録に失敗しました。");
                return false;
            }

            _added = true;
            return true;
        });
    }

    public void Hide()
    {
        if (!_added)
        {
            return;
        }

        _messageWindow.Invoke(() =>
        {
            var data = BuildData();
            TrayNativeMethods.Shell_NotifyIcon(TrayNativeMethods.NIM_DELETE, ref data);
            _added = false;
        });
    }

    /// <summary>
    /// トレイ通知を出す。
    /// </summary>
    /// <param name="title">通知のタイトル。</param>
    /// <param name="message">本文。</param>
    /// <param name="isWarning">警告として出すか。</param>
    /// <remarks>
    /// 起動時のホットキー登録失敗や DB 書き込み失敗のように、
    /// 画面を開いていなくても伝える必要があるものに使う。
    /// **同一セッション中に何度も出さないこと**は呼び出し側の責務。
    /// </remarks>
    public bool Notify(string title, string message, bool isWarning = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_added)
        {
            return false;
        }

        return _messageWindow.Invoke(() =>
        {
            var data = BuildData();
            data.uFlags |= TrayNativeMethods.NIF_INFO;
            data.szInfoTitle = Truncate(title, 63);
            data.szInfo = Truncate(message, 255);
            data.dwInfoFlags = isWarning ? TrayNativeMethods.NIIF_WARNING : TrayNativeMethods.NIIF_INFO;

            if (TrayNativeMethods.Shell_NotifyIcon(TrayNativeMethods.NIM_MODIFY, ref data))
            {
                return true;
            }

            _logger.LogWarning("トレイ通知を表示できませんでした。");
            return false;
        });
    }

    /// <summary><c>NOTIFYICONDATAW</c> の固定長フィールドに収める。溢れると呼び出しが失敗する。</summary>
    private static string Truncate(string value, int maxLength) =>
        string.IsNullOrEmpty(value) ? string.Empty
        : value.Length <= maxLength ? value
        : value[..maxLength];

    private TrayNativeMethods.NOTIFYICONDATAW BuildData() =>
        new()
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<TrayNativeMethods.NOTIFYICONDATAW>(),
            hWnd = _messageWindow.Handle,
            uID = IconId,
            uFlags = TrayNativeMethods.NIF_MESSAGE | TrayNativeMethods.NIF_ICON | TrayNativeMethods.NIF_TIP,
            uCallbackMessage = NativeMethods.WM_TRAY_CALLBACK,
            hIcon = _icon,
            szTip = _tooltip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };

    /// <summary>
    /// 同梱アイコンを読み込む。無ければシステムの既定アイコンで代替する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 通知領域に合う大きさを <c>SM_CXSMICON</c> で問い合わせて指定する。
    /// 高 DPI では 16 px より大きくなるため、決め打ちにすると滲む。
    /// </para>
    /// <para>
    /// <c>LoadImage</c> で読んだハンドルは呼び出し側が破棄する。
    /// <c>Shell_NotifyIcon</c> へ渡した後、アイコンを差し替えるときに解放する。
    /// </para>
    /// </remarks>
    private IntPtr LoadApplicationIcon()
    {
        var path = IconFilePath;
        if (path is not null)
        {
            var handle = TrayNativeMethods.LoadImage(
                IntPtr.Zero,
                path,
                TrayNativeMethods.IMAGE_ICON,
                TrayNativeMethods.GetSystemMetrics(TrayNativeMethods.SM_CXSMICON),
                TrayNativeMethods.GetSystemMetrics(TrayNativeMethods.SM_CYSMICON),
                TrayNativeMethods.LR_LOADFROMFILE);

            if (handle != IntPtr.Zero)
            {
                _ownsIcon = true;
                return handle;
            }

            _logger.LogWarning("同梱アイコンを読み込めませんでした: {Path}", path);
        }

        _ownsIcon = false;
        return TrayNativeMethods.LoadIcon(IntPtr.Zero, new IntPtr(TrayNativeMethods.IDI_APPLICATION));
    }

    /// <summary>
    /// 同梱アイコンのパス。無ければ <c>null</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **通知領域は単色のアイコンで揃える。**タスクバーの背景に対して十分な明暗差が要るので、
    /// 明るい背景用と暗い背景用の 2 つを持ち、テーマで選ぶ。
    /// </para>
    /// <para>
    /// **どちらも見つからなければ、色付きの <c>spellbook.ico</c> へ落とす。**
    /// 見た目は揃わないが、アイコンが消えて常駐に気づけなくなるよりはよい。
    /// </para>
    /// </remarks>
    private static string? IconFilePath
    {
        get
        {
            var assets = Path.Combine(AppContext.BaseDirectory, "assets");

            // 明るいタスクバーには暗い絵、暗いタスクバーには明るい絵を載せる。
            var name = IsLightTaskbar() ? "spellbook-tray-on-light.ico" : "spellbook-tray-on-dark.ico";

            foreach (var candidate in new[] { name, "spellbook.ico" })
            {
                var path = Path.Combine(assets, candidate);
                if (File.Exists(path))
                {
                    return path;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// タスクバーが明るいテーマか。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **アプリのテーマ（<c>AppsUseLightTheme</c>）ではなく、システムのテーマを見る。**
    /// Windows は 2 つを別々に設定でき、アイコンが載るのはタスクバーのほう。
    /// </para>
    /// <para>
    /// **値が読めないときは「暗い」とみなす。**Windows 11 の既定がダークのタスクバーで、
    /// 外したときの被害が小さい（明るい絵は暗い背景でも輪郭が残る）。
    /// </para>
    /// </remarks>
    internal static bool IsLightTaskbar()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");

            return key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// テーマが変わったのでアイコンを読み直す。
    /// </summary>
    /// <remarks>
    /// **出していないときは何もしない。**次に <see cref="Show"/> を呼んだ時点で読み直される。
    /// </remarks>
    private void OnThemeChanged()
    {
        if (_disposed || !_added)
        {
            return;
        }

        _logger.LogInformation("テーマの切り替えを検知しました。トレイアイコンを読み直します。");
        _messageWindow.Invoke(RefreshIcon);
    }

    private void RefreshIcon()
    {
        ReleaseIcon();
        _icon = LoadApplicationIcon();

        var data = BuildData();
        data.uFlags = TrayNativeMethods.NIF_ICON;
        if (!TrayNativeMethods.Shell_NotifyIcon(TrayNativeMethods.NIM_MODIFY, ref data))
        {
            _logger.LogWarning("トレイアイコンの差し替えに失敗しました。");
        }
    }

    /// <summary><c>LoadImage</c> で読んだハンドルを自分で破棄する必要があるか。</summary>
    private bool _ownsIcon;

    private void ReleaseIcon()
    {
        if (_ownsIcon && _icon != IntPtr.Zero)
        {
            TrayNativeMethods.DestroyIcon(_icon);
        }

        _icon = IntPtr.Zero;
        _ownsIcon = false;
    }

    private void OnTaskbarCreated()
    {
        // Explorer の再起動でアイコンが消えている。登録し直す。
        _logger.LogInformation("Explorer の再起動を検知しました。トレイアイコンを再登録します。");
        _added = false;
        Show();
    }

    private void OnTrayCallback(TrayCallbackEventArgs args)
    {
        switch (ResolveClick(args.Message))
        {
            case TrayClickAction.Show:
                // メニューを経由しない。**メニュー項目「起動」と同じ通知を出す**ので、
                // 受け側（App）はどちらから来たかを区別しなくてよい。
                CommandInvoked?.Invoke(TrayMenuCommand.Show);
                break;

            case TrayClickAction.Menu:
                ShowMenu();
                break;
        }
    }

    /// <summary>
    /// 押されたボタンに対応する動作を返す。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **左クリックはメイン画面、右クリックはメニュー。**常駐アプリの一般的な割り当てに揃える。
    /// 当初は左右どちらでもメニューを出していたが、それだと**ダブルクリックが成立しない**
    /// （2 回目が来る前に 1 回目でメニューが開き、以降の入力をメニューが取る）。
    /// </para>
    /// <para>
    /// <c>WM_LBUTTONDBLCLK</c> も同じ「表示」にする。左クリックの時点で既に表示しているので
    /// 2 回目は空振りだが、**割り当てを書いておかないと将来また衝突する。**
    /// 表示は何度呼んでも同じ状態になる（前面化するだけ）ので実害は無い。
    /// </para>
    /// </remarks>
    internal static TrayClickAction ResolveClick(uint message) => message switch
    {
        TrayNativeMethods.WM_LBUTTONUP or TrayNativeMethods.WM_LBUTTONDBLCLK => TrayClickAction.Show,
        TrayNativeMethods.WM_RBUTTONUP or TrayNativeMethods.WM_CONTEXTMENU => TrayClickAction.Menu,
        _ => TrayClickAction.None,
    };

    /// <summary>メニューを表示し、選ばれた項目を通知する。</summary>
    public void ShowMenu()
    {
        var command = _messageWindow.Invoke(ShowMenuCore);
        if (command != TrayMenuCommand.None)
        {
            CommandInvoked?.Invoke(command);
        }
    }

    private TrayMenuCommand ShowMenuCore()
    {
        var menu = TrayNativeMethods.CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return TrayMenuCommand.None;
        }

        try
        {
            TrayNativeMethods.AppendMenu(menu, TrayNativeMethods.MF_STRING, (nuint)TrayMenuCommand.Show, "起動");

            // 設定は「起動」の隣に置く。**「終了」とは区切り線で分ける。**
            // 押し間違えると常駐が止まり、次は自分で起動し直すことになる。
            TrayNativeMethods.AppendMenu(
                menu, TrayNativeMethods.MF_STRING, (nuint)TrayMenuCommand.Settings, "設定");

            TrayNativeMethods.AppendMenu(menu, TrayNativeMethods.MF_SEPARATOR, 0, null);
            TrayNativeMethods.AppendMenu(menu, TrayNativeMethods.MF_STRING, (nuint)TrayMenuCommand.Exit, "終了");

            TrayNativeMethods.GetCursorPos(out var point);

            // TrackPopupMenu の前に前面化しないと、メニューの外をクリックしても閉じない。
            NativeMethods.SetForegroundWindow(_messageWindow.Handle);

            var selected = TrayNativeMethods.TrackPopupMenuEx(
                menu,
                TrayNativeMethods.TPM_RIGHTBUTTON | TrayNativeMethods.TPM_RETURNCMD,
                point.x,
                point.y,
                _messageWindow.Handle,
                IntPtr.Zero);

            // 既知の不具合への対処。これを送らないとメニューが閉じたあとの描画が乱れる。
            NativeMethods.PostMessage(_messageWindow.Handle, TrayNativeMethods.WM_NULL, IntPtr.Zero, IntPtr.Zero);

            return Enum.IsDefined((TrayMenuCommand)selected) ? (TrayMenuCommand)selected : TrayMenuCommand.None;
        }
        finally
        {
            TrayNativeMethods.DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _messageWindow.TrayCallback -= OnTrayCallback;
        _messageWindow.ThemeChanged -= OnThemeChanged;
        _messageWindow.TaskbarCreated -= OnTaskbarCreated;

        try
        {
            Hide();
        }
        catch (ObjectDisposedException)
        {
            // メッセージウィンドウが先に破棄されている場合。アイコンも一緒に消えている。
        }
        catch (InvalidOperationException)
        {
        }

        ReleaseIcon();
        _disposed = true;
    }
}
