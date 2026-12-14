using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace Spellbook.App;

/// <summary>
/// タイトルバーを出すウィンドウの見た目を揃える。
/// </summary>
/// <remarks>
/// <para>
/// **どちらも既定では効かない。**アンパッケージの WinUI 3 は、実行ファイルの
/// <c>ApplicationIcon</c> を見ずに既定のアイコンを出す。配色も OS のテーマを見ないため、
/// ダークテーマでもタイトルバーだけが白いままになる。
/// </para>
/// <para>
/// **設定画面だけに書いていたものをここへ移した**。非表示の指定とお気に入りの
/// 管理画面には無く、設定画面から開いた先だけタイトルバーが白いままになっていた。
/// ウィンドウが増えるたびに写すと、また同じ取りこぼしが起きる。
/// </para>
/// <para>
/// メイン画面はタイトルバーを出していない（<c>MainWindow.ConfigureWindow</c>）ので使わない。
/// </para>
/// </remarks>
internal sealed class WindowChrome
{
    private readonly Window _window;
    private Microsoft.UI.Windowing.AppWindowTitleBar? _titleBar;

    /// <summary>自前で読んだアイコン。ウィンドウを閉じるときに解放する。</summary>
    private IntPtr _smallIcon;
    private IntPtr _bigIcon;

    private WindowChrome(Window window) => _window = window;

    /// <summary>
    /// アイコンとタイトルバーの配色を当て、テーマの切り替えに追従させる。
    /// </summary>
    /// <remarks>
    /// <c>InitializeComponent()</c> の後、<c>Content</c> が入ってから呼ぶこと。
    /// 配色は <c>Content</c> の <c>ActualTheme</c> を見て決める。
    /// </remarks>
    public static void Apply(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        var chrome = new WindowChrome(window);
        chrome.Attach();
    }

    private void Attach()
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(_window);
        var windowId = Win32Interop.GetWindowIdFromWindow(handle);
        var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId);

        ApplyWindowIcon(handle);

        _titleBar = appWindow.TitleBar;
        ApplyTitleBarTheme();

        // 表示中にテーマが切り替わることもある。追従させる。
        if (_window.Content is FrameworkElement root)
        {
            root.ActualThemeChanged += (_, _) => ApplyTitleBarTheme();
        }
    }

    /// <summary>
    /// タイトルバーとタスク切り替えのアイコンを、寸法ごとに読み分けて設定する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>AppWindow.SetIcon(パス)</c> は**使わない**。寸法を渡せず、実機では 64×64 を 1 つだけ読んで
    /// <c>ICON_SMALL</c> と <c>ICON_BIG</c> の両方に入れる（実測）。タイトルバーは小アイコンの枠
    /// （200% 表示で 32）にそれを縮小して描くため、`.ico` に入れた 32 px 以下の意匠が使われない。
    /// </para>
    /// <para>
    /// <c>LoadImage</c> に枠の寸法を渡すと、その寸法に最も近いエントリが選ばれる。小アイコンには
    /// 32 px、大アイコンには 64 px のエントリがそのまま使われ、縮小によるにじみも無くなる。
    /// 寸法は <c>GetSystemMetricsForDpi</c> でウィンドウの DPI に合わせて取る。
    /// </para>
    /// </remarks>
    private void ApplyWindowIcon(IntPtr handle)
    {
        // 読めないときは既定のアイコンのままにする。ここで落とすほどの事ではない。
        var iconPath = Path.Combine(AppContext.BaseDirectory, "assets", "spellbook.ico");
        if (!File.Exists(iconPath))
        {
            return;
        }

        var dpi = GetDpiForWindow(handle);
        var smallSize = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
        var bigSize = GetSystemMetricsForDpi(SM_CXICON, dpi);

        _smallIcon = LoadImage(IntPtr.Zero, iconPath, IMAGE_ICON, smallSize, smallSize, LR_LOADFROMFILE);
        _bigIcon = LoadImage(IntPtr.Zero, iconPath, IMAGE_ICON, bigSize, bigSize, LR_LOADFROMFILE);

        if (_smallIcon != IntPtr.Zero)
        {
            SendMessage(handle, WM_SETICON, (IntPtr)ICON_SMALL, _smallIcon);
        }

        if (_bigIcon != IntPtr.Zero)
        {
            SendMessage(handle, WM_SETICON, (IntPtr)ICON_BIG, _bigIcon);
        }

        // 共有アイコンではないので、閉じるときに自分で解放する。
        _window.Closed += (_, _) =>
        {
            if (_smallIcon != IntPtr.Zero)
            {
                DestroyIcon(_smallIcon);
                _smallIcon = IntPtr.Zero;
            }

            if (_bigIcon != IntPtr.Zero)
            {
                DestroyIcon(_bigIcon);
                _bigIcon = IntPtr.Zero;
            }
        };
    }

    /// <summary>タイトルバーの配色を現在のテーマに合わせる。</summary>
    private void ApplyTitleBarTheme()
    {
        if (_titleBar is null
            || !Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        // ハイコントラストでは触らない。システムの配色をそのまま使う。
        var theme = _window.Content is FrameworkElement root ? root.ActualTheme : ElementTheme.Default;
        if (theme == ElementTheme.Default)
        {
            return;
        }

        var dark = theme == ElementTheme.Dark;

        // 地の色は本文と同じ資源の値（ダーク #202020 / ライト #F3F3F3）に合わせる。
        var background = dark ? Color.FromArgb(255, 32, 32, 32) : Color.FromArgb(255, 243, 243, 243);
        var foreground = dark ? Colors.White : Colors.Black;
        var inactiveForeground = dark ? Color.FromArgb(255, 150, 150, 150) : Color.FromArgb(255, 120, 120, 120);
        var hover = dark ? Color.FromArgb(255, 51, 51, 51) : Color.FromArgb(255, 233, 233, 233);
        var pressed = dark ? Color.FromArgb(255, 64, 64, 64) : Color.FromArgb(255, 219, 219, 219);

        // 追加のテーマでは、その地と文字に合わせる。合わせないと本文の上に
        // Windows の色のタイトルバーが載る。
        if (ThemeApplier.PaletteOf(_window) is { } palette)
        {
            background = ThemeApplier.ToColor(palette.Background);
            foreground = ThemeApplier.ToColor(palette.Text);
            inactiveForeground = ThemeApplier.ToColor(palette.TextTertiary);
            hover = ThemeApplier.ToColor(palette.Hover);
            pressed = ThemeApplier.ToColor(palette.Selection);
        }

        _titleBar.BackgroundColor = background;
        _titleBar.InactiveBackgroundColor = background;
        _titleBar.ForegroundColor = foreground;
        _titleBar.InactiveForegroundColor = inactiveForeground;

        // ボタンの地はタイトルバーと同じにする。指定しないと既定の白が残る。
        _titleBar.ButtonBackgroundColor = background;
        _titleBar.ButtonInactiveBackgroundColor = background;
        _titleBar.ButtonForegroundColor = foreground;
        _titleBar.ButtonInactiveForegroundColor = inactiveForeground;
        _titleBar.ButtonHoverBackgroundColor = hover;
        _titleBar.ButtonHoverForegroundColor = foreground;
        _titleBar.ButtonPressedBackgroundColor = pressed;
        _titleBar.ButtonPressedForegroundColor = foreground;
    }

    private const uint WM_SETICON = 0x0080;
    private const int ICON_SMALL = 0;
    private const int ICON_BIG = 1;
    private const uint IMAGE_ICON = 1;
    private const uint LR_LOADFROMFILE = 0x0010;

    /// <summary>小アイコンの寸法（100% で 16）。</summary>
    private const int SM_CXSMICON = 49;

    /// <summary>大アイコンの寸法（100% で 32）。</summary>
    private const int SM_CXICON = 11;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(
        IntPtr instance, string name, uint type, int cx, int cy, uint load);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern int GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, int dpi);
}
