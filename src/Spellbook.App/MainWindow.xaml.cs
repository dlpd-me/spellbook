using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Collections.ObjectModel;
using Microsoft.UI.Xaml.Input;
using Spellbook.App.ViewModels;
using Spellbook.Core.Domain;
using Spellbook.Core.Folders;
using Spellbook.Core.Settings;
using Spellbook.Platform.Windows.Shell;
using Windows.System;

namespace Spellbook.App;

/// <summary>
/// メイン画面。
/// </summary>
/// <remarks>
/// 判定ロジックは <see cref="MainViewModel"/> と <see cref="KeyRouter"/> に置き、
/// ここは表示と入力の受け渡しに徹する。
/// </remarks>
public sealed partial class MainWindow : Window
{
    /// <summary>先読みをまとめる窓。同期の連続した反映を 1 回にする。</summary>
    public static readonly TimeSpan PreloadDelay = TimeSpan.FromMilliseconds(500);

    private readonly MainViewModel _viewModel;
    private readonly Spellbook.Platform.Windows.Icons.IconProvider? _iconProvider;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _preloadTimer;
    private KeyRouter _keyRouter;

    /// <summary>一覧の更新中か。途中の状態を表示へ反映させないための目印。</summary>
    private bool _isUpdatingResults;

    /// <summary>表示中か。表示中は先読みで一覧を入れ替えない。</summary>
    private bool _isVisible;

    public MainWindow(
        MainViewModel viewModel,
        HotkeySettings hotkeys,
        WindowSettings? initialWindow,
        Spellbook.Platform.Windows.Icons.IconProvider? iconProvider = null)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _keyRouter = new KeyRouter(hotkeys);
        _iconProvider = iconProvider;

        InitializeComponent();

        Title = "Spellbook";
        ResultList.ItemsSource = _viewModel.Results;

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(OpenProgress, Messages.Opening);

        _viewModel.PropertyChanged += (_, _) => UpdateVisualState();

        // テーマの色を検索欄にも当てる。窓を閉じても App が持ち続けるので外さない。
        ThemeApplier.PaletteApplied += OnPaletteApplied;
        _viewModel.HideRequested += Hide;
        _viewModel.ResultsUpdating += () => _isUpdatingResults = true;
        _viewModel.ResultsUpdated += OnResultsUpdated;
        _viewModel.SelectionRestored += OnSelectionRestored;
        _viewModel.Results.CollectionChanged += (_, _) => UpdateVisualState();
        _viewModel.AppResults.CollectionChanged += (_, _) => UpdateVisualState();
        _viewModel.FavoriteResults.CollectionChanged += (_, _) => UpdateVisualState();

        // IME の変換中は検索しない。TextChanged は変換中にも来る。
        SearchBox.TextCompositionStarted += OnSearchCompositionStarted;
        SearchBox.TextCompositionEnded += OnSearchCompositionEnded;

        // **処理済みのキーも受け取る。**一覧にフォーカスがあると ListViewItem が Enter を
        // 先に処理して Handled を立てるため、素の購読では「開く」がここへ届かない。
        // 二重に動くのを避ける仕分けは OnKeyDown 側で行う。
        RootGrid.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown), handledEventsToo: true);

        // 先読み。Tick は UI スレッドで走るので、一覧をそのまま触れる。
        _preloadTimer = DispatcherQueue.CreateTimer();
        _preloadTimer.Interval = PreloadDelay;
        _preloadTimer.IsRepeating = false;
        _preloadTimer.Tick += (_, _) => _ = PreloadAsync();

        LoadAppIcon();
        AppIcon.Loaded += OnAppIconLoaded;
        SearchBox.SizeChanged += (_, _) => AlignAppIcon();
        ConfigureWindow(initialWindow);
        UpdateVisualState();
    }

    /// <summary>設定画面を開く要求。</summary>
    public event Action? SettingsRequested;

    /// <summary>ウィンドウが閉じられた（＝非表示にした）。</summary>
    public event Action? Hidden;

    /// <summary>
    /// 常駐の終了要求。
    /// </summary>
    /// <remarks>
    /// **ここで <c>Application.Exit</c> を呼ばない。**終了の手順（DB を閉じる、監視を止める、
    /// トレイアイコンを消す）は <c>App</c> が持っている。ウィンドウが勝手に落とすと片付けが飛ぶ。
    /// </remarks>
    public event Action? ExitRequested;

    public MainViewModel ViewModel => _viewModel;

    /// <summary>ショートカットの変更を反映する。</summary>
    public void UpdateHotkeys(HotkeySettings hotkeys) => _keyRouter = new KeyRouter(hotkeys);

    /// <summary>
    /// ウィンドウの挙動。
    /// </summary>
    private void ConfigureWindow(WindowSettings? initialWindow)
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(handle);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        if (appWindow.GetOverlappedPresenter() is { } presenter)
        {
            // 表示中は最前面。設定項目は設けない。
            presenter.IsAlwaysOnTop = true;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;

            // OS のタイトルバーを出さない（doc/mockups の枠なし表示）。
            // 枠は残すのでリサイズ境界は効く。タイトルバーが無い分、移動の掴み代は
            // アプリのアイコンが担う（<see cref="OnAppIconPointerPressed"/>）。
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        }

        // 常駐アプリのためタスクバーへ出さない。
        appWindow.IsShownInSwitchers = false;

        // 設定の window.* は実効の大きさを意図した値。物理ピクセルへ換算して渡す。
        var width = RowPresentation.ScaleForWindow(handle, initialWindow?.Width ?? WindowSettings.DefaultWidth);
        var height = RowPresentation.ScaleForWindow(handle, initialWindow?.Height ?? WindowSettings.DefaultHeight);
        appWindow.Resize(new Windows.Graphics.SizeInt32(width, height));

        if (initialWindow is { Left: { } left, Top: { } top })
        {
            appWindow.Move(new Windows.Graphics.PointInt32(left, top));
        }
        else
        {
            MoveToDisplayCenter(appWindow);
        }

        // 閉じる操作はウィンドウの破棄ではなく非表示化とする。
        appWindow.Closing += (_, args) =>
        {
            args.Cancel = true;
            Hide();
        };

        Activated += OnActivated;
    }

    /// <summary>
    /// 検索欄の左に出すアイコン。読めなければ場所ごと畳む。
    /// </summary>
    /// <remarks>
    /// **モードで差し替える**。<see cref="SyncModeIcon"/> が呼び直す。
    /// </remarks>
    private void LoadAppIcon() => SyncModeIcon();

    /// <summary>
    /// いまのモードを画面と読み上げへ反映する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **モードで変わるものはここ 1 か所で決める。**アイコン・アイコンの読み上げ名・
    /// 入力欄の読み上げ名の 3 つ。以前は入力欄の名前だけ <c>SyncLauncher</c> と
    /// <c>SyncFavorites</c> に散っており、フォルダパネルのぶんが抜けていた。
    /// 別々に決めると食い違う。
    /// </para>
    /// <para>
    /// **差し替えるのは <c>Source</c> だけ。**この要素はウィンドウの掴み代を兼ねている
    /// ので、作り直すとその役目を失う。
    /// </para>
    /// <para>
    /// **トレイアイコンは差し替えない。**あちらは常駐していることを示すもので、
    /// いま何のモードを見ているかとは関係が無い。
    /// </para>
    /// <para>
    /// **フォルダパネルもここで差し替える**。モードではないが、
    /// 入力欄がこの階層の絞り込みになる以上、入力欄の左は「いま何を絞っているか」を示す。
    /// </para>
    /// <para>
    /// モード用のアイコンが見つからなければ既定（<c>spellbook.ico</c>）へ落とす。
    /// アイコンが消えるより、色が揃わないほうがましという判断。
    /// </para>
    /// </remarks>
    private void SyncModeIcon()
    {
        // **優先はフォルダパネル → お気に入り → アプリ**。
        // フォルダパネルは全幅で覆うので、その間の入力欄は階層の絞り込みになる。
        // 「いま操作している一覧」を示すのが役目。
        var (name, spoken, searchBoxName) = _viewModel switch
        {
            { IsFolderPanelOpen: true } =>
                ("spellbook-folder-mode.ico", "フォルダパネルを表示しています", "この階層を絞り込む"),
            { IsFavoritesOpen: true } =>
                ("spellbook-favorites-mode.ico", "お気に入りを表示しています", "表示名・パス・#タグ で絞り込む"),
            { IsLauncherOpen: true } =>
                ("spellbook-app-mode.ico", "アプリランチャーを表示しています", "アプリ名で絞り込む"),
            _ =>
                (DefaultIconFileName, "Recent Files を表示しています", "検索語、または / でコマンド"),
        };

        // **入力欄の名前は毎回入れ直す。**アイコンと違って読み込みを伴わないので、
        // 早期に戻る前に済ませる。フォーカスは常に入力欄にあるため、
        // 読み上げが実際に拾うのはこちら。
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SearchBox, searchBoxName);

        // **倍率が変わったら同じアイコンでも読み直す**。合う寸法のフレームが変わるため。
        var scale = CurrentIconScale();

        if (_modeIconName == name && _modeIconScale == scale)
        {
            return;
        }

        var image = LoadModeIcon(name, scale) ?? LoadModeIcon(DefaultIconFileName, scale);

        if (image is null)
        {
            // 掴み代ごと畳む。中身が無い器だけ残しても掴めない。
            AppIconHandle.Visibility = Visibility.Collapsed;
            return;
        }

        _modeIconName = name;
        _modeIconScale = scale;
        AppIconHandle.Visibility = Visibility.Visible;
        AppIcon.Source = image;

        // ラベルを外した以上、アイコンが「いま何のモードか」を持つ唯一の要素になる。
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(AppIcon, spoken);
    }

    private static Microsoft.UI.Xaml.Media.Imaging.BitmapSource? LoadModeIcon(string fileName, double scale) =>
        RowPresentation.LoadApplicationIcon(
            Path.Combine(AppContext.BaseDirectory, "assets", fileName), AppIconSize, scale);

    /// <summary>
    /// アイコンを描く先の表示倍率。
    /// </summary>
    /// <remarks>
    /// 表示後は <c>XamlRoot.RasterizationScale</c>（モニターをまたぐと変わる）。
    /// 起動直後はまだ <c>XamlRoot</c> が無いので、ウィンドウの DPI から求める。
    /// </remarks>
    private double CurrentIconScale() =>
        AppIcon.XamlRoot?.RasterizationScale
        ?? RowPresentation.ScaleOfWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));

    /// <summary>
    /// 表示倍率の変化を見張り始める。
    /// </summary>
    /// <remarks>
    /// <c>XamlRoot</c> は表示されてから付くので、ここで購読する。<c>Loaded</c> は表示し直すたびに
    /// 来ることがあるため、購読は 1 度だけにする。起動時にウィンドウの DPI から読んだ倍率と
    /// 食い違っていれば、ここで読み直す。
    /// </remarks>
    private void OnAppIconLoaded(object sender, RoutedEventArgs e)
    {
        if (_isWatchingIconScale || AppIcon.XamlRoot is not { } root)
        {
            return;
        }

        _isWatchingIconScale = true;
        root.Changed += OnAppIconXamlRootChanged;
        SyncModeIcon();
        AlignAppIcon();
    }

    /// <summary>
    /// 倍率が変わったら（別の倍率のモニターへ移した、表示倍率の設定を変えた）アイコンを読み直す。
    /// </summary>
    /// <remarks>
    /// <c>Changed</c> は大きさが変わっただけでも来る。倍率が同じなら何もしない。
    /// </remarks>
    private void OnAppIconXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (sender.RasterizationScale != _modeIconScale)
        {
            SyncModeIcon();
            AlignAppIcon();
        }
    }

    /// <summary>
    /// アイコンを入力欄の縦の中央へ、画素の境目に揃えて置く。
    /// </summary>
    /// <remarks>
    /// <c>VerticalAlignment="Center"</c> に任せると、入力欄の高さとの差が奇数の画素のときに
    /// 半画素ずれて置かれ、100% 表示でぼやけた（<c>UseLayoutRounding</c> を明示しても変わらない）。
    /// </remarks>
    private void AlignAppIcon() =>
        AppIconHandle.Margin = new Thickness(
            0, RowPresentation.CenteredOffset(SearchBox.ActualHeight, AppIconSize, CurrentIconScale()), 0, 0);

    /// <summary>通常の一覧で出すアイコン。モード用が無いときの落とし先も兼ねる。</summary>
    private const string DefaultIconFileName = "spellbook.ico";

    /// <summary>いま入っているアイコンの名前。**同じなら読み直さない。**</summary>
    private string? _modeIconName;

    /// <summary>いま入っているアイコンを選んだときの表示倍率。</summary>
    private double _modeIconScale;

    /// <summary><see cref="OnAppIconXamlRootChanged"/> を購読済みか。</summary>
    private bool _isWatchingIconScale;

    /// <summary>
    /// アイコンの表示寸法（論理ピクセル）。検索欄の高さ（約 60）に見合う大きさ。
    /// <c>MainWindow.xaml</c> の <c>AppIcon</c> の <c>Width</c> / <c>Height</c> と揃えること。
    /// </summary>
    private const int AppIconSize = 48;

    /// <summary>ドラッグでウィンドウを移動している最中か。</summary>
    private bool _isDraggingWindow;

    /// <summary>ドラッグ開始時のウィンドウ位置とカーソル位置。いずれも物理ピクセル。</summary>
    private Windows.Graphics.PointInt32 _dragWindowOrigin;
    private POINT _dragCursorOrigin;

    /// <summary>
    /// アプリのアイコンを掴んでウィンドウを動かす。
    /// </summary>
    /// <remarks>
    /// <para>
    /// タイトルバーを出していないため（<see cref="ConfigureWindow"/>）、ウィンドウを動かす手段が
    /// 他に無い。
    /// </para>
    /// <para>
    /// <c>WM_NCLBUTTONDOWN</c> を投げて OS の移動ループへ渡す定石は**使えない**。
    /// WinUI 3 のポインタ入力は子の <c>Microsoft.UI.Content.DesktopChildSiteBridge</c> へ届くため、
    /// 最上位ウィンドウの移動ループがマウスの動きを受け取れない（実機で確認。押下は届くが
    /// ウィンドウは 1 ピクセルも動かない）。そのため移動は自前で行う。
    /// </para>
    /// <para>
    /// カーソル位置は <c>GetCursorPos</c>、移動は <c>AppWindow.Move</c> で、どちらも物理ピクセル。
    /// 単位が揃っているため DPI の換算は要らない（<see cref="RowPresentation.ScaleForWindow"/> の
    /// ような換算をここで挟むと 200% 環境で 2 倍動いてしまう）。
    /// </para>
    /// </remarks>
    private void OnAppIconPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Microsoft.UI.Xaml.UIElement element
            || !e.GetCurrentPoint(element).Properties.IsLeftButtonPressed
            || !element.CapturePointer(e.Pointer))
        {
            return;
        }

        GetCursorPos(out _dragCursorOrigin);
        _dragWindowOrigin = AppWindow.Position;
        _isDraggingWindow = true;
        _iconMoved = false;

        e.Handled = true;
    }

    /// <summary>掴んだまま動かしている間、カーソルの移動量だけウィンドウを動かす。</summary>
    private void OnAppIconPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingWindow)
        {
            return;
        }

        GetCursorPos(out var current);

        var dx = current.X - _dragCursorOrigin.X;
        var dy = current.Y - _dragCursorOrigin.Y;

        // **押しただけか、動かしたか。**離したときにモードを送るかどうかの判定に使う。
        // 押した瞬間の微動でモードが変わらないよう、しきい値を置く。
        if (Math.Abs(dx) > IconClickSlop || Math.Abs(dy) > IconClickSlop)
        {
            _iconMoved = true;
        }

        AppWindow.Move(new Windows.Graphics.PointInt32(
            _dragWindowOrigin.X + dx,
            _dragWindowOrigin.Y + dy));

        e.Handled = true;
    }

    /// <summary>
    /// 押した位置からこれだけ動いたら「動かした」とみなす（物理ピクセル）。
    /// </summary>
    /// <remarks>
    /// 0 にすると、押した拍子の 1 ピクセルでモードが変わらなくなる。大きくすると、
    /// 少し動かして戻したつもりがモードの切り替えになる。マウスのクリック判定と同じ程度に取る。
    /// </remarks>
    private const int IconClickSlop = 3;

    /// <summary>離したら終わり。捕捉を失った場合も同じ扱いにする。</summary>
    private void OnAppIconPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingWindow)
        {
            return;
        }

        _isDraggingWindow = false;

        if (sender is Microsoft.UI.Xaml.UIElement element)
        {
            element.ReleasePointerCapture(e.Pointer);
        }

        // 動かさずに離したなら「押した」とみなし、次のモードへ送る。
        // **入力欄へフォーカスを戻す。**掴み代は `IsTabStop = false` なので、
        // ここで戻さないとキー入力の行き先が無くなる。
        if (!_iconMoved)
        {
            _ = ViewModel.CycleModeAsync();
            SearchBox.Focus(FocusState.Programmatic);
        }

        e.Handled = true;
    }

    /// <summary>押してから離すまでにウィンドウが動いたか。</summary>
    private bool _iconMoved;

    // ---- アイコンの右クリックメニュー----

    private void OnIconMenuSettingsClick(object sender, RoutedEventArgs e) =>
        SettingsRequested?.Invoke();

    private void OnIconMenuCloseClick(object sender, RoutedEventArgs e) => Hide();

    /// <summary>
    /// 配色の切り替え要求。保存して当てるのは <c>App</c>。
    /// </summary>
    /// <remarks>
    /// **ここで当てない。**開いているウィンドウを知っているのも、保存の手順を持っているのも
    /// <c>App</c>。ここで当てると、設定画面のプルダウンと食い違う。
    /// </remarks>
    public event Action<AppTheme>? ThemeRequested;

    /// <summary>いまの配色を返す。メニューを開くたびに読み、印を付ける。</summary>
    public Func<AppTheme>? CurrentThemeProvider { get; set; }

    /// <summary>
    /// テーマの子メニューを作り直し、いまの値に印を付ける。
    /// </summary>
    /// <remarks>
    /// **項目は <see cref="ThemeCatalog"/> から作る。**XAML に並べると、テーマを足したときに
    /// 設定画面とこちらの片方だけが増える。
    /// </remarks>
    private void OnIconMenuOpening(object? sender, object e)
    {
        var current = CurrentThemeProvider?.Invoke() ?? AppTheme.System;

        ThemeMenu.Items.Clear();
        foreach (var entry in ThemeCatalog.All)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = entry.DisplayName,
                GroupName = "Theme",
                IsChecked = entry.Theme == current,
            };

            var theme = entry.Theme;
            item.Click += (_, _) => ThemeRequested?.Invoke(theme);
            ThemeMenu.Items.Add(item);
        }
    }

    // ---- 検索欄の地の色----

    /// <summary>検索欄が XAML で持つ地と選択の色。Windows の配色へ戻すときに書き戻す。</summary>
    private Dictionary<(string Theme, string Key), object>? _searchBoxDefaults;

    /// <summary>検索欄の地と選択の鍵。XAML の <c>SearchBox</c> の上書きと揃える。</summary>
    private static readonly string[] SearchBoxBackgroundKeys =
    [
        "TextControlBackground",
        "TextControlBackgroundPointerOver",
        "TextControlBackgroundFocused",
    ];

    /// <summary>
    /// テーマの色を検索欄へ当てる。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **検索欄は自分の資源で地の色を上書きしている**（枠を消して明度差だけで示す）。
    /// 要素の資源はウィンドウの資源より先に引かれるので、<see cref="ThemeApplier"/> が
    /// ウィンドウへ置いた色はここに届かない。追加のテーマのときだけ、ここの値を差し替える。
    /// </para>
    /// <para>
    /// **ハイコントラストの辞書には触らない。**<see cref="ThemeApplier"/> もハイコントラストでは
    /// 色を渡してこない。
    /// </para>
    /// </remarks>
    private void OnPaletteApplied(Window window, ThemePalette? palette)
    {
        if (!ReferenceEquals(window, this))
        {
            return;
        }

        var dictionaries = SearchBox.Resources.ThemeDictionaries;

        if (_searchBoxDefaults is null)
        {
            _searchBoxDefaults = [];
            foreach (var theme in new[] { "Default", "Light" })
            {
                if (dictionaries.TryGetValue(theme, out var value) && value is ResourceDictionary d)
                {
                    foreach (var key in SearchBoxBackgroundKeys.Append("TextControlSelectionHighlightColor"))
                    {
                        if (d.TryGetValue(key, out var original))
                        {
                            _searchBoxDefaults[(theme, key)] = original;
                        }
                    }
                }
            }
        }

        foreach (var theme in new[] { "Default", "Light" })
        {
            if (!dictionaries.TryGetValue(theme, out var value) || value is not ResourceDictionary d)
            {
                continue;
            }

            foreach (var key in SearchBoxBackgroundKeys.Append("TextControlSelectionHighlightColor"))
            {
                if (palette is null)
                {
                    if (_searchBoxDefaults.TryGetValue((theme, key), out var original))
                    {
                        d[key] = original;
                    }

                    continue;
                }

                var color = key == "TextControlSelectionHighlightColor" ? palette.TextSelection : palette.Input;
                d[key] = new Microsoft.UI.Xaml.Media.SolidColorBrush(ThemeApplier.ToColor(color));
            }
        }
    }

    private void OnIconMenuExitClick(object sender, RoutedEventArgs e) => ExitRequested?.Invoke();

    /// <summary>
    /// 版と出所を出す。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **専用のウィンドウを作らない。**出すのは 3 行で、閉じる以外にできることが無い。
    /// <c>ContentDialog</c> なら <c>XamlRoot</c> を渡すだけで済み、テーマも親から降りてくる。
    /// </para>
    /// <para>
    /// **開いている間はメイン画面を隠さない。**自動非表示はフォーカスを失ったときに走るので、
    /// 抑止しないと自分が出したダイアログごと消える。
    /// </para>
    /// </remarks>
    private async void OnIconMenuAboutClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Spellbook について",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"Spellbook {SettingsViewModel.VersionText}\n\n"
                    + "最近使ったファイル・フォルダを探して開く常駐アプリ。\n"
                    + "設定とデータの置き場所: "
                    + Spellbook.Platform.Windows.Settings.SettingsService.DefaultDirectory,
            },
            CloseButtonText = "閉じる",
            DefaultButton = ContentDialogButton.Close,
        };

        var suppressed = IsSettingsOpen;
        IsSettingsOpen = true;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            IsSettingsOpen = suppressed;
            SearchBox.Focus(FocusState.Programmatic);
        }
    }

    private void OnAppIconPointerCaptureLost(object sender, PointerRoutedEventArgs e) =>
        _isDraggingWindow = false;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    private static void MoveToDisplayCenter(AppWindow appWindow)
    {
        var area = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Nearest);
        if (area is null)
        {
            return;
        }

        appWindow.Move(new Windows.Graphics.PointInt32(
            area.WorkArea.X + ((area.WorkArea.Width - appWindow.Size.Width) / 2),
            area.WorkArea.Y + ((area.WorkArea.Height - appWindow.Size.Height) / 2)));
    }

    /// <summary>
    /// フォーカスを失ったら非表示にする。
    /// ただし「開く」処理の実行中と設定画面が開いている間は抑止する。
    /// </summary>
    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            return;
        }

        if (_viewModel.IsOpenInProgress)
        {
            // 開いた先のアプリが前面を取ったかもしれない。Excel がパスワードを
            // 尋ねている間はシェルが返らないので、これを合図に「開けた」とする。
            // 閉じるかどうかは ViewModel が決める（存在確認の最中なら数えない）。
            _viewModel.NotifyDeactivatedDuringOpen();
            return;
        }

        if (IsSettingsOpen)
        {
            return;
        }

        Hide();
    }

    private bool _isSettingsOpen;

    /// <summary>
    /// 設定画面が開いているか。開いている間は自動非表示を抑止する。
    /// </summary>
    /// <remarks>
    /// あわせて最前面も解除する。メイン画面は表示中ずっと最前面のため、
    /// 解除しないと設定画面を覆い隠してしまう。抑止の意図は「勝手に消えないこと」であって
    /// 「他のウィンドウより前に居座ること」ではない。
    /// </remarks>
    public bool IsSettingsOpen
    {
        get => _isSettingsOpen;
        set
        {
            _isSettingsOpen = value;
            SetAlwaysOnTop(!value);
        }
    }

    private void SetAlwaysOnTop(bool onTop)
    {
        if (AppWindow.GetOverlappedPresenter() is { } presenter)
        {
            presenter.IsAlwaysOnTop = onTop;
        }
    }

    /// <summary>
    /// 表示する。入力欄を空にし、選択を先頭へ戻す。
    /// </summary>
    /// <remarks>
    /// **一覧を用意してからウィンドウを出す**。順序を逆にすると、出した直後に
    /// 前回の一覧が見え、検索が返った時点で入れ替わる。常駐していない環境では毎回
    /// 先読みが空振りするため、この順序だけが効く。
    ///
    /// 待つのは 1 万件でも数十 ms。ホットキーからの表示は
    /// 200 ms の目標に収まる。
    /// </remarks>
    public async Task ShowAndFocusAsync()
    {
        _isVisible = true;
        _preloadTimer.Stop();

        // 既定モードへ戻してから内容を決める。切り替えに一覧の読み直しが要るため非同期。
        await _viewModel.PrepareForShowAsync();

        // 検索欄の内容は ViewModel が決める（既定は空、設定が有効なら直前の検索語）。
        SearchBox.Text = _viewModel.SearchText;
        SearchBox.SelectAll();

        // 先読みが間に合っていなければ、ここで用意する。出すのはその後。
        if (!_viewModel.IsPreloaded)
        {
            await _viewModel.PreloadAsync();
        }

        AppWindow.Show();
        Activate();

        // 取り置いた「開く」の失敗はここで出す。一覧を用意した後でないと消される。
        _viewModel.NotifyShown();

        // フォーカスは表示時に常に検索欄へ置く。
        SearchBox.Focus(FocusState.Programmatic);
    }

    public void Hide()
    {
        _isVisible = false;

        // **非表示になった事実を先に渡す**。再表示の段はここで残した状態を見る。
        // 先読み（RequestPreload）より前に呼ぶこと。順序を逆にすると、先読みが
        // 古い状態のまま計画を立てる。
        _viewModel.NotifyHidden();

        AppWindow.Hide();
        Hidden?.Invoke();

        // 次の表示に備えて初期表示の内容を用意しておく。
        // 直前の検索語で絞った一覧を残したままにすると、次の表示でそれが一瞬見える。
        RequestPreload();
    }

    /// <summary>
    /// 先読みをやり直す。DB が変わったときと、非表示にしたときに呼ぶ。
    /// </summary>
    /// <remarks>
    /// **表示中は一覧を入れ替えない。** 操作中に動くと選択がずれる。
    /// 無効化だけして、次に非表示になったときに用意し直す。
    /// </remarks>
    public void RequestPreload()
    {
        _viewModel.InvalidatePreload();

        if (_isVisible)
        {
            return;
        }

        // 連続して届く（.lnk が次々に書き換わる）ため、最後の 1 回にまとめる。
        _preloadTimer.Stop();
        _preloadTimer.Start();
    }

    /// <summary>
    /// 先読みを実行する。表示に切り替わっていたら取りやめる。
    /// </summary>
    private async Task PreloadAsync()
    {
        if (_isVisible)
        {
            return;
        }

        await _viewModel.PreloadAsync();
    }

    /// <summary>
    /// 入力欄が変わった。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **こちらが写した結果として届いた通知は捨てる**。
    /// <c>TextChanged</c> は**非同期に届く**ので、代入を挟んでフラグを立てても間に合わない。
    /// 立てたフラグは通知が来る前に戻っており、素通りする。
    /// </para>
    /// <para>
    /// 判定は値の比較で行う。ViewModel の値と同じなら、利用者が打ったものではない。
    /// 打った場合は必ず食い違う（打つ前の値が ViewModel に入っているため）。
    /// </para>
    /// </remarks>
    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchBox.Text == _viewModel.SearchText)
        {
            return;
        }

        // IME の変換中は検索しない。確定は OnSearchCompositionEnded が受ける。
        _viewModel.OnSearchTextChanged(SearchBox.Text, _isImeComposing);
    }

    /// <summary>
    /// IME が変換中か。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **`TextBox` の <c>TextCompositionStarted</c> / <c>TextCompositionEnded</c> で立て下げする。**
    /// 以前は IMM32（<c>ImmGetCompositionString</c>）でトップレベルウィンドウの合成文字列を
    /// 見ていたが、WinUI 3 の文字入力は子ウィンドウ（<c>DesktopChildSiteBridge</c>）へ届き、
    /// IME との会話は TSF が担う。IMM32 からは変換中でも合成文字列が見えず、判定が常に
    /// 「変換中ではない」になっていた。**変換中に検索が走り、一覧の更新で変換が確定させられる**
    /// のはこのため（利用者からの報告）。
    /// </para>
    /// <para>
    /// 変換が終わったときは確定後の文字列で検索を始める。<c>TextChanged</c> は変換中にも
    /// 来ており（ViewModel が捨てている）、確定の時点でもう一度来るとは限らない。
    /// </para>
    /// </remarks>
    private bool _isImeComposing;

    private void OnSearchCompositionStarted(TextBox sender, TextCompositionStartedEventArgs args) =>
        _isImeComposing = true;

    private void OnSearchCompositionEnded(TextBox sender, TextCompositionEndedEventArgs args)
    {
        _isImeComposing = false;

        // 確定した文字列で検索を始める。変換中に捨てた TextChanged の代わり。
        // ViewModel 側は同じ文字列ならデバウンスを張り直すだけで、二重には走らない。
        _viewModel.OnSearchTextChanged(SearchBox.Text, isImeComposing: false);
    }

    /// <remarks>
    /// 更新中に一覧側の選択が外れるのは、行の差し替えに巻き込まれただけで利用者の操作ではない。
    /// これを取り込むと選択が -1 へ落ち、網掛けがちらつく。
    /// </remarks>
    private void OnResultSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingResults)
        {
            return;
        }

        if (ResultList.SelectedIndex != _viewModel.SelectedIndex)
        {
            _viewModel.SelectedIndex = ResultList.SelectedIndex;
        }
    }

    /// <summary>ダブルクリックは <c>Enter</c> と同じ動作。</summary>
    private void OnResultDoubleTapped(object sender, DoubleTappedRoutedEventArgs e) =>
        _ = OpenAsync(OpenMode.DefaultApplication);

    // ---- アプリランチャー----

    /// <summary>アプリ一覧の行。表示用の文字列まで作って渡す。</summary>
    private readonly ObservableCollection<AppRow> _appRows = [];

    private void OnAppDoubleTapped(object sender, DoubleTappedRoutedEventArgs e) =>
        _ = _viewModel.LaunchSelectedAppAsync();

    /// <summary>
    /// アプリ一覧の行が実体化した時点でアイコンを差し込む。
    /// </summary>
    /// <remarks>
    /// 拡張子からは取れない。Microsoft Store のアプリは実体のパスを持たず、解析名も拡張子を
    /// 持たないため、`shell:AppsFolder{解析名}` として解決する（<c>IconProvider.GetForApp</c>）。
    /// 仮想化された一覧では同じコンテナが使い回されるので、毎回設定し直す。
    /// </remarks>
    private void OnAppContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue
            || _iconProvider is null
            || args.ItemContainer.ContentTemplateRoot is not Grid root
            || args.Item is not AppRow row)
        {
            return;
        }

        if (root.FindName("AppIconImage") is Image image)
        {
            var icon = _iconProvider.GetForApp(row.Entry.ParsingName);
            image.Source = icon is null ? null : RowPresentation.ToWriteableBitmap(icon);
        }
    }

    private void OnAppSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AppList.SelectedIndex >= 0)
        {
            _viewModel.SelectedIndex = AppList.SelectedIndex;
        }
    }

    /// <summary>
    /// アプリランチャーの表示を ViewModel へ合わせる。
    /// </summary>
    /// <remarks>
    /// 一覧は入れ替える。詳細パネルのように重ねない。
    /// </remarks>
    private void SyncLauncher()
    {
        var open = _viewModel.IsLauncherOpen;

        // ViewModel が入力を空にしたら、表示も合わせる。合わせないと `//` が残ったまま
        // 絞り込みに使われ、どのアプリにも一致しなくなる（実機で確認）。
        if (SearchBox.Text != _viewModel.SearchText)
        {
            SearchBox.Text = _viewModel.SearchText;
            SearchBox.SelectionStart = SearchBox.Text.Length;
        }

        AppList.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ResultList.Visibility = open ? Visibility.Collapsed : Visibility.Visible;

        // 入力欄の読み上げ名は SyncModeIcon が 1 か所で決める。

        if (open)
        {
            RebuildAppRows();
        }
        else
        {
            _appRows.Clear();
        }

        SyncAppScanBanner();
    }

    /// <summary>
    /// アプリ一覧の中身を ViewModel へ合わせる。
    /// </summary>
    /// <remarks>
    /// **中身が同じなら作り直さない**。フォルダパネルと同じ理由で、
    /// 選択が動いただけで入れ替えると一覧の位置が定まらない。
    /// </remarks>
    private void RebuildAppRows()
    {
        if (AppList.ItemsSource is null)
        {
            AppList.ItemsSource = _appRows;
        }

        if (AppRowsChanged())
        {
            _appRows.Clear();
            foreach (var entry in _viewModel.AppResults)
            {
                _appRows.Add(AppRow.From(entry));
            }
        }

        if (_viewModel.SelectedIndex >= 0
            && _viewModel.SelectedIndex < _appRows.Count
            && AppList.SelectedIndex != _viewModel.SelectedIndex)
        {
            AppList.SelectedIndex = _viewModel.SelectedIndex;
        }
    }

    /// <summary>アプリ一覧の中身が入れ替わったか。</summary>
    /// <remarks>
    /// <c>AppRow</c> は毎回作り直すので、実体ではなく**元の <c>AppEntry</c>** を照合する。
    /// </remarks>
    private bool AppRowsChanged()
    {
        if (_appRows.Count != _viewModel.AppResults.Count)
        {
            return true;
        }

        for (var i = 0; i < _appRows.Count; i++)
        {
            if (!ReferenceEquals(_appRows[i].Entry, _viewModel.AppResults[i]))
            {
                return true;
            }
        }

        return false;
    }

    // ---- お気に入り----

    /// <summary>お気に入りの行。表示用の文字列まで作って渡す。</summary>
    private readonly ObservableCollection<FavoriteRow> _favoriteRows = [];

    /// <summary>ダブルクリックは <c>Enter</c> と同じ動作。</summary>
    private void OnFavoriteDoubleTapped(object sender, DoubleTappedRoutedEventArgs e) =>
        _ = _viewModel.OpenSelectedFavoriteAsync(OpenMode.DefaultApplication);

    private void OnFavoriteSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FavoritesList.SelectedIndex >= 0)
        {
            _viewModel.SelectedIndex = FavoritesList.SelectedIndex;
        }
    }

    /// <summary>
    /// 行が実体化した時点でアイコンを差し込む。
    /// </summary>
    /// <remarks>
    /// アイコンは対象の種別と拡張子から引く（<c>SHGFI_USEFILEATTRIBUTES</c>）。
    /// **実体へは触れない。**
    /// </remarks>
    private void OnFavoriteContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue
            || _iconProvider is null
            || args.ItemContainer.ContentTemplateRoot is not Grid root
            || args.Item is not FavoriteRow row)
        {
            return;
        }

        if (root.FindName("FavoriteIconImage") is Image image)
        {
            var icon = row.Entry.IsFolder
                ? _iconProvider.GetForFolder()
                : _iconProvider.GetForExtension(
                    Spellbook.Core.Text.TextNormalizer.GetExtension(row.Entry.TargetPath));

            image.Source = icon is null ? null : RowPresentation.ToWriteableBitmap(icon);
        }

        // 見つからない記録がある行は淡くする。**行は外さない。**
        args.ItemContainer.Opacity = row.IsMissing ? 0.55 : 1.0;
    }

    /// <summary>
    /// お気に入りの表示を ViewModel へ合わせる。
    /// </summary>
    /// <remarks>一覧は入れ替える（アプリランチャーと同じ）。詳細パネルのように重ねない。</remarks>
    private void SyncFavorites()
    {
        var open = _viewModel.IsFavoritesOpen;

        // ViewModel が入力を空にしたら表示も合わせる。合わせないと `/favorites` が残り、
        // 絞り込みに使われてどれにも一致しなくなる（ランチャーで踏んだのと同じ）。
        if (SearchBox.Text != _viewModel.SearchText)
        {
            SearchBox.Text = _viewModel.SearchText;
            SearchBox.SelectionStart = SearchBox.Text.Length;
        }

        FavoritesList.Visibility = open ? Visibility.Visible : Visibility.Collapsed;

        if (open)
        {
            // ランチャーとは同時に立たない。あちらの表示は SyncLauncher が畳む。
            ResultList.Visibility = Visibility.Collapsed;

            RebuildFavoriteRows();
        }
        else
        {
            _favoriteRows.Clear();
        }

        // **1 件も無いと絞り込み 0 件を分ける**。
        var message = _viewModel switch
        {
            { HasNoFavorites: true } => Messages.NoFavorites,
            { IsFavoriteListEmpty: true } => Messages.NoFavoriteMatches,
            _ => null,
        };

        FavoritesEmptyText.Text = message ?? string.Empty;
        FavoritesEmptyText.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// お気に入りの中身を ViewModel へ合わせる。
    /// </summary>
    /// <remarks>**中身が同じなら作り直さない**。選択が動いただけで入れ替えない。</remarks>
    private void RebuildFavoriteRows()
    {
        if (FavoritesList.ItemsSource is null)
        {
            FavoritesList.ItemsSource = _favoriteRows;
        }

        if (FavoriteRowsChanged())
        {
            _favoriteRows.Clear();
            foreach (var entry in _viewModel.FavoriteResults)
            {
                _favoriteRows.Add(FavoriteRow.From(entry));
            }
        }

        if (_viewModel.SelectedIndex >= 0
            && _viewModel.SelectedIndex < _favoriteRows.Count
            && FavoritesList.SelectedIndex != _viewModel.SelectedIndex)
        {
            FavoritesList.SelectedIndex = _viewModel.SelectedIndex;
        }
    }

    /// <summary>
    /// 一覧の中身が入れ替わったか。
    /// </summary>
    /// <remarks>
    /// <c>FavoriteRow</c> は毎回作り直すので、実体ではなく**元の <c>FavoriteEntry</c>** を照合する
    /// （<c>AppRow</c> と同じ）。
    /// </remarks>
    private bool FavoriteRowsChanged()
    {
        if (_favoriteRows.Count != _viewModel.FavoriteResults.Count)
        {
            return true;
        }

        for (var i = 0; i < _favoriteRows.Count; i++)
        {
            if (!ReferenceEquals(_favoriteRows[i].Entry, _viewModel.FavoriteResults[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 走査の進捗と失敗を出す。
    /// </summary>
    /// <remarks>
    /// ランチャーを表示している間だけ出す。失敗はトレイ通知にしない。
    /// </remarks>
    private void SyncAppScanBanner()
    {
        if (!_viewModel.IsLauncherOpen)
        {
            AppScanBanner.Visibility = Visibility.Collapsed;
            return;
        }

        switch (_viewModel.AppScanStatus)
        {
            case AppScanStatus.Scanning:
                var (scanned, total) = _viewModel.AppScanProgress;
                AppScanText.Text = Messages.AppScanProgress(
                    scanned, total, isFirstScan: !_viewModel.HasCompletedAppScan);
                AppScanBanner.Visibility = Visibility.Visible;
                break;

            case AppScanStatus.Failed:
                AppScanText.Text = Messages.AppScanFailure;
                AppScanBanner.Visibility = Visibility.Visible;
                break;

            default:
                AppScanBanner.Visibility = Visibility.Collapsed;
                break;
        }
    }

    /// <summary>
    /// 行が可視化された時点でアイコンを差し込む。
    /// </summary>
    /// <remarks>
    /// <see cref="Spellbook.Platform.Windows.Icons.IconProvider"/> は拡張子単位でキャッシュし、
    /// <c>SHGFI_USEFILEATTRIBUTES</c> で実ファイルへ触れない。
    /// 仮想化された一覧では同じコンテナが使い回されるため、毎回設定し直す。
    /// </remarks>
    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            return;
        }

        RequestMoreIfLastRealized(args.ItemIndex);

        if (args.ItemContainer.ContentTemplateRoot is not Grid root
            || args.Item is not Core.Domain.SearchResultItem item)
        {
            return;
        }

        // 幅に応じてパスを省略する。ウィンドウ幅が変わると次の実体化で追随する。
        // アイコンを出せない構成でもパスは必ず入れる。XAML 側に束縛が無いため、
        // ここで入れ損ねると空欄のまま残る。
        if (root.FindName("PathText") is TextBlock pathText)
        {
            pathText.Text = RowPresentation.EllipsizedPath(item.TargetPath, AvailablePathWidth);
        }

        // 行末の番号と読み上げ名。どちらも行の**位置**に依るため x:Bind では表せない。
        // 位置は差分更新で行の内容だけが差し替わっても変わらない。
        if (root.FindName("PositionText") is TextBlock positionText)
        {
            positionText.Text = RowPresentation.PositionLabel(args.ItemIndex);
        }

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            root, RowPresentation.AutomationName(item, args.ItemIndex));

        if (_iconProvider is null)
        {
            return;
        }

        if (root.FindName("IconImage") is Image image)
        {
            var icon = item.TargetKind == Core.Domain.TargetKind.Folder
                ? _iconProvider.GetForFolder()
                : _iconProvider.GetForExtension(item.Extension);

            image.Source = icon is null ? null : RowPresentation.ToWriteableBitmap(icon);
        }
    }

    /// <summary>
    /// 末尾の行が実体化したら次の 20 件を読む。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 契機にスクロール位置を使ってはいけない。一覧が画面に収まっているうちは
    /// <c>ScrollViewer</c> がスクロールできず、スクロール操作の通知が一度も来ないため、
    /// 10 件が収まる大きさのウィンドウでは 11 件目へ永久に到達できない。
    /// </para>
    /// <para>
    /// 仮想化された一覧は、表示に必要な行だけコンテナを作る。**末尾の行のコンテナが作られた**
    /// ということは、表示できる行を使い切ったということ。収まりきらない場合はスクロールで
    /// 末尾へ近づいたときに、収まる場合は最初の表示の時点で成立する。どちらも
    /// 「足りなくなったら読む」という同じ判定で扱える。
    /// </para>
    /// <para>
    /// 読み込みの開始は次の番へ回す。この通知は一覧の配置処理の最中に届くため、
    /// その場で <see cref="ObservableCollection{T}"/> を触ると配置をやり直させてしまう。
    /// 連続する要求と、古い検索の結果は <see cref="MainViewModel.LoadMoreAsync"/> 側で弾く。
    /// </para>
    /// <para>
    /// **これだけでは足りない。** 差分更新では内容が変わらない行のコンテナは
    /// 作り直されず、通知が一度も来ないことがある。<see cref="RequestMoreIfEndReached"/> を参照。
    /// </para>
    /// </remarks>
    private void RequestMoreIfLastRealized(int itemIndex)
    {
        if (!_viewModel.HasMore || itemIndex < _viewModel.Results.Count - 1)
        {
            return;
        }

        RequestMore();
    }

    /// <summary>
    /// 末尾に到達しているなら次の 20 件を読む。
    /// </summary>
    /// <remarks>
    /// <para>
    /// コンテナの実体化（<see cref="RequestMoreIfLastRealized"/>）だけを契機にすると、
    /// 再表示のときに追加読み込みが起きない。常駐から再表示すると同じ検索が走り直すが、
    /// 差分更新は内容が変わらない行に手を触れないため、末尾行のコンテナが
    /// 作り直されず通知が来ない。前回読み込んだ 11 件目以降は
    /// <see cref="MainViewModel.Results"/> から消えているので、一覧は 10 件で止まったままになる。
    /// </para>
    /// <para>
    /// そこで、実体化に頼らず**スクロール位置**で判定する経路を併せて持つ。
    /// 末尾まで残りが無ければ読む。一覧が画面に収まっていてスクロールできない場合は
    /// <c>ScrollableHeight</c> が 0 なので、この式がそのまま成立する。
    /// </para>
    /// </remarks>
    private void RequestMoreIfEndReached()
    {
        if (!_viewModel.HasMore || ResultScrollViewer is not { } scroll)
        {
            return;
        }

        // 端数の丸めで最後の 1 ピクセルに届かないことがあるため、わずかに余裕を持たせる。
        if (scroll.ScrollableHeight - scroll.VerticalOffset > 1)
        {
            return;
        }

        RequestMore();
    }

    /// <remarks>
    /// 一覧の配置処理の最中に呼ばれることがあるため、開始は次の番へ回す。
    /// 連続する要求と、古い検索の結果は <see cref="MainViewModel.LoadMoreAsync"/> 側で弾く。
    /// </remarks>
    private void RequestMore() =>
        DispatcherQueue.TryEnqueue(() => _ = _viewModel.LoadMoreAsync());

    /// <summary>末尾の判定待ちを予約済みか。1 回の更新につき 1 回だけ見る。</summary>
    private bool _endCheckScheduled;

    /// <summary>
    /// 配置が終わってから末尾に到達しているかを見る。
    /// </summary>
    /// <remarks>
    /// 一覧を更新した直後は、追加・削除した行がまだ配置されておらず
    /// <c>ScrollableHeight</c> が古い。次の配置を 1 回だけ待ってから判定する。
    /// </remarks>
    private void ScheduleEndCheck()
    {
        if (_endCheckScheduled || !_viewModel.HasMore)
        {
            return;
        }

        _endCheckScheduled = true;
        ResultList.LayoutUpdated += OnLayoutUpdatedForEndCheck;
    }

    private void OnLayoutUpdatedForEndCheck(object? sender, object e)
    {
        ResultList.LayoutUpdated -= OnLayoutUpdatedForEndCheck;
        _endCheckScheduled = false;

        RequestMoreIfEndReached();
    }

    /// <summary>一覧の <see cref="ScrollViewer"/>。既定のテンプレートの内側にあるため木を辿って取る。</summary>
    private ScrollViewer? ResultScrollViewer
    {
        get
        {
            if (_resultScrollViewer is not null)
            {
                return _resultScrollViewer;
            }

            _resultScrollViewer = FindDescendant<ScrollViewer>(ResultList);
            if (_resultScrollViewer is not null)
            {
                // スクロールで末尾へ届いたときの経路。実体化の通知より確実。
                _resultScrollViewer.ViewChanged += (_, _) => RequestMoreIfEndReached();
            }

            return _resultScrollViewer;
        }
    }

    private ScrollViewer? _resultScrollViewer;

    private static T? FindDescendant<T>(DependencyObject root)
        where T : DependencyObject
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            if (FindDescendant<T>(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    /// <summary>
    /// パスの表示に使える幅。アイコン列と日時列、行末の番号列、余白を差し引く。
    /// </summary>
    /// <remarks>
    /// <para>内訳（<c>MainWindow.xaml</c> の列定義と対応する。合計 232）。</para>
    /// <list type="bullet">
    ///   <item><description>アイコン列 32 + <c>ColumnSpacing</c> 12 = 44</description></item>
    ///   <item><description>日時列 108 + <c>ColumnSpacing</c> 12 = 120</description></item>
    ///   <item><description>行末の番号列 16 + <c>ColumnSpacing</c> 12 = 28</description></item>
    ///   <item><description>行の左右余白と縦スクロールバーの見込み 40</description></item>
    /// </list>
    /// <para>
    /// 番号を行頭から行末へ移しても合計は変わらない（差し引く列が移動しただけ）。
    /// </para>
    /// <para>
    /// 差し引かないと、省略の判定が実際より広い幅で行われ、末尾が切り落とされる。
    /// 逆に引きすぎると、余裕があるのに短縮される。
    /// </para>
    /// </remarks>
    private double AvailablePathWidth =>
        Math.Max(0, ResultList.ActualWidth - 232);

    /// <summary>
    /// ウィンドウ幅が変わったらパスの省略をやり直す。
    /// </summary>
    private void OnResultListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) < 1)
        {
            return;
        }

        foreach (var item in _viewModel.Results)
        {
            // ListViewItem とは書かない。Native AOT では基底の SelectorItem の実体で返り、判定が外れる。
            if (ResultList.ContainerFromItem(item) is Microsoft.UI.Xaml.Controls.Primitives.SelectorItem { ContentTemplateRoot: Grid root }
                && root.FindName("PathText") is TextBlock pathText)
            {
                pathText.Text = RowPresentation.EllipsizedPath(item.TargetPath, AvailablePathWidth);
            }
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var gesture = new KeyGesture(GetModifiers(), (uint)e.Key);

        // 一覧や検索欄が既に処理したキー。handledEventsToo で購読しているのでここへも届く。
        // **選択の移動とパネルのスクロールは、処理済みなら手を出さない。**
        // 一覧が自分で選択を動かした後に同じ量を足すと、1 回の ↓ で 2 つ進む。
        // 一覧側の移動は SelectionChanged 経由で ViewModel に入る（OnResultSelectionChanged）。
        var alreadyHandled = e.Handled;

        // Alt+1〜Alt+5。**該当が無くても必ず消費する。**
        // 消費しないと Alt の押下が OS のメニュー起動として処理され、通知音が鳴る。
        // 詳細パネルを開いている間は一覧が出ていないので開かないが、消費だけは同じくする。
        if (KeyRouter.ResolveOpenPosition(gesture) is { } position)
        {
            if (!_viewModel.IsDetailOpen)
            {
                // アプリランチャーとフォルダパネルでも同じ位置指定が使える。
                // フォルダパネルでは先頭の実項目が 1 番目。画面の番号と揃う。
                _ = _viewModel switch
                {
                    { IsFolderPanelOpen: true } => _viewModel.ActivateFolderRowAtAsync(position),
                    { IsLauncherOpen: true } => _viewModel.LaunchAppAtAsync(position),
                    { IsFavoritesOpen: true } => _viewModel.OpenFavoriteAtAsync(position),
                    _ => OpenAtAsync(position),
                };
            }

            e.Handled = true;
            return;
        }

        // **フォルダパネルを開いている間の `Tab` は、入力欄と一覧の 2 か所だけを回す**。
        // 背後の Recent Files の一覧は全幅のパネルで覆われていて見えないのに、
        // 既定の順序ではそこへも止まる。見えない場所へ枠が飛ぶと、次にどこへ行くか読めない。
        if (_viewModel.IsFolderPanelOpen
            && (uint)e.Key == VirtualKeyTab
            && gesture.Modifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            MoveFolderPanelFocus();
            e.Handled = true;
            return;
        }

        var hasResults = _viewModel switch
        {
            { IsFolderPanelOpen: true } => _viewModel.FolderRows.Count > 0,
            { IsLauncherOpen: true } => _viewModel.AppResults.Count > 0,
            { IsFavoritesOpen: true } => _viewModel.FavoriteResults.Count > 0,
            _ => _viewModel.Results.Count > 0,
        };

        var command = _keyRouter.Resolve(
            gesture,
            hasResults,
            _viewModel.IsDetailOpen,
            _viewModel.IsLauncherOpen,
            _viewModel.IsFolderPanelOpen,
            _viewModel.IsFavoritesOpen);

        if (alreadyHandled && IsNavigation(command))
        {
            return;
        }

        switch (command)
        {
            case MainWindowCommand.MoveSelectionUp:
                _viewModel.MoveSelection(-1);
                SyncSelectionToList();
                break;

            case MainWindowCommand.MoveSelectionDown:
                _viewModel.MoveSelection(1);
                SyncSelectionToList();
                break;

            case MainWindowCommand.OpenWithDefaultApp:
                _ = OpenAsync(OpenMode.DefaultApplication);
                break;

            case MainWindowCommand.OpenParentFolder:
                _ = OpenAsync(OpenMode.ParentFolder);
                break;

            case MainWindowCommand.OpenSettings:
                SettingsRequested?.Invoke();
                break;

            case MainWindowCommand.OpenDetail:
                _ = _viewModel.OpenDetailAsync();
                break;

            case MainWindowCommand.CloseDetail:
                _viewModel.CloseDetail();
                break;

            case MainWindowCommand.ScrollDetailUp:
                ScrollDetail(-1);
                break;

            case MainWindowCommand.ScrollDetailDown:
                ScrollDetail(1);
                break;

            case MainWindowCommand.OpenFolderPanel:
                _ = _viewModel.OpenFolderPanelAsync();
                break;

            case MainWindowCommand.CloseFolderPanel:
                // `Ctrl+→` も明示的な「やめる」。覚えている場所を捨てる。
                // キーワードは戻ってくるので、空にせず ViewModel へ合わせる。
                _viewModel.CloseFolderPanel(forget: true);
                SyncSearchBoxText();
                break;

            case MainWindowCommand.ActivateFolderRow:
                _ = _viewModel.ActivateFolderRowAsync();
                break;

            case MainWindowCommand.OpenFolderRowInExplorer:
                _ = _viewModel.OpenFolderRowInExplorerAsync();
                break;

            case MainWindowCommand.GoFolderUp:
                _ = _viewModel.GoFolderUpAsync();
                break;

            case MainWindowCommand.CopyFolderPath:
                _viewModel.CopyFolderPath();
                break;

            case MainWindowCommand.CopySelectedPath:
                _viewModel.CopySelectedFolderRowPath();
                break;

            case MainWindowCommand.GoFolderBack:
                _ = _viewModel.GoFolderBackAsync();
                break;

            case MainWindowCommand.GoFolderForward:
                _ = _viewModel.GoFolderForwardAsync();
                break;

            case MainWindowCommand.CloseWindow:
                // 開いているものを上から 1 段だけ閉じる。
                // 詳細パネル → 検索キーワード→ フォルダパネル → 既定モードへ戻る
                // → ウィンドウ。順序の判断は ViewModel 側に置いてある（テストできるように）。
                // **閉じるのは `CloseWindow` のときだけ**。以前は
                // 「1 段閉じた」側を列挙して残りを `default` で閉じていたが、
                // 段を足したときに列挙し忘れると**ウィンドウごと消える。**
                // 実際にお気に入り（`LeftFavorites`）で踏んだ。
                switch (_viewModel.HandleEscape())
                {
                    case EscapeAction.CloseWindow:
                        Hide();
                        break;

                    case EscapeAction.ClosedDetail:
                        // 入力欄は触っていない。
                        break;

                    default:
                        // 1 段閉じた。入力欄の中身が変わる。
                        // **空とは限らない**ので写すだけ。
                        SyncSearchBoxText();
                        break;
                }

                break;

            default:
                // Tab は既定のフォーカス移動に任せる。
                return;
        }

        e.Handled = true;
    }

    /// <summary>
    /// 一覧や検索欄が自分で処理し得る操作か。処理済みなら重ねて実行しない。
    /// </summary>
    /// <remarks>
    /// 履歴の移動（`Alt+←` / `Alt+→`）は入れない。**そもそもキーとして届かず**
    /// <c>WM_APPCOMMAND</c> で受けているので、二重に動く経路が無い。
    /// </remarks>
    private static bool IsNavigation(MainWindowCommand command) =>
        command is MainWindowCommand.MoveSelectionUp
            or MainWindowCommand.MoveSelectionDown
            or MainWindowCommand.ScrollDetailUp
            or MainWindowCommand.ScrollDetailDown;

    /// <summary><c>Tab</c> の仮想キーコード。</summary>
    private const uint VirtualKeyTab = 0x09;

    /// <summary>
    /// フォルダパネルを開いている間の <c>Tab</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 行き先は**入力欄と一覧の 2 か所だけ**。<c>Shift</c> の有無で変わらないのは、
    /// 2 か所しかない以上どちらへ回っても同じ場所へ着くため。
    /// </para>
    /// <para>
    /// **背後の一覧を無効にする方法は採らない。**`IsEnabled` を落とすとせり出しの
    /// 途中（約 150 ms）に灰色になったものが見え、`Visibility` を畳むと同じ間だけ
    /// 一覧が消える。焦点の行き先をこちらで決めれば、見た目に触れずに済む。
    /// </para>
    /// </remarks>
    private void MoveFolderPanelFocus()
    {
        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(RootGrid.XamlRoot);

        if (ReferenceEquals(focused, SearchBox))
        {
            FolderList.Focus(FocusState.Programmatic);
            return;
        }

        SearchBox.Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// 入力欄を ViewModel の値へ合わせる。
    /// </summary>
    /// <remarks>
    /// **空にするとは限らない。**フォルダパネルを閉じたときは、開いたときに消した
    /// キーワードが戻ってくる。決めるのは ViewModel で、ここは写すだけ。
    /// </remarks>
    private void SyncSearchBoxText()
    {
        if (SearchBox.Text == _viewModel.SearchText)
        {
            return;
        }

        SearchBox.Text = _viewModel.SearchText;
        SearchBox.SelectionStart = SearchBox.Text.Length;
    }

    private async Task OpenAsync(OpenMode mode)
    {
        // アプリランチャーでは選択中のアプリを起動する。
        // 親フォルダを開く経路はランチャーに無いので、ここへは来ない。
        if (_viewModel.IsLauncherOpen)
        {
            await _viewModel.LaunchSelectedAppAsync();
            return;
        }

        // お気に入りは `Ctrl+Enter` も出す。アプリランチャーと違い、
        // 必ず実体のパスを持つので親フォルダを開ける。
        if (_viewModel.IsFavoritesOpen)
        {
            await _viewModel.OpenSelectedFavoriteAsync(mode);
            return;
        }

        if (!_viewModel.CanOpenSelected)
        {
            return;
        }

        await _viewModel.OpenSelectedAsync(mode);
    }

    /// <summary>
    /// 一覧の上から <paramref name="position"/> 番目を開く。
    /// </summary>
    /// <remarks>
    /// 件数が足りなければ ViewModel 側が何もしない。選択の移動は ViewModel の
    /// <c>OpenAtAsync</c> が最初の待機に入る前に済ませるため、ここで表示を合わせれば
    /// **開いている間ずっと**対象の行に網掛けが乗る。存在確認で最大 3 秒待つ経路
    /// でも、どの行を開こうとしているかが見える。
    /// </remarks>
    private async Task OpenAtAsync(int position)
    {
        var open = _viewModel.OpenAtAsync(position);
        SyncSelectionToList();

        await open;
    }

    /// <summary>
    /// 一覧の更新が終わった。ここで 1 回だけ表示を合わせる。
    /// </summary>
    /// <param name="replaced">入れ替えだったか。<c>false</c> なら追加読み込み。</param>
    /// <remarks>
    /// 入れ替えのときはスクロールも先頭へ戻す。差分更新では行が残るため、
    /// 一覧を作り直していた頃と違って自動では戻らない。追加読み込みでは戻さない。
    /// スクロールで読み込んだ直後に先頭へ引き戻してしまうため。
    /// </remarks>
    private void OnResultsUpdated(bool replaced)
    {
        _isUpdatingResults = false;
        UpdateVisualState();

        if (replaced && _viewModel.Results.Count > 0)
        {
            ResultList.ScrollIntoView(_viewModel.Results[0]);
        }

        // 末尾がすでに見えているなら続きを読む。
        ScheduleEndCheck();
    }

    /// <summary>
    /// フォルダパネルを閉じて選択を戻した。その行まで送る。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **戻す前の検索で一覧は先頭へ送られている**（<see cref="OnResultsUpdated"/>）。
    /// 選択だけ戻しても、画面の外の行に網掛けが乗るだけで選択が外れたように見える。
    /// </para>
    /// <para>
    /// 次の番へ回すのは、行を差し替えたばかりで**まだ配置が済んでいない**ため
    /// （<see cref="SyncFolderSelection"/> と同じ理由）。
    /// </para>
    /// </remarks>
    private void OnSelectionRestored() =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_viewModel.IsFolderPanelOpen)
            {
                SyncSelectionToList();
            }
        });

    private void SyncSelectionToList()
    {
        // フォルダパネルは重ねて出しているので、開いている間はそちらが操作の対象になる。
        if (_viewModel.IsFolderPanelOpen)
        {
            if (FolderList.SelectedIndex != _viewModel.SelectedIndex)
            {
                FolderList.SelectedIndex = _viewModel.SelectedIndex;
            }

            if (_viewModel.SelectedFolderRow is { } row)
            {
                FolderList.ScrollIntoView(row);
            }

            return;
        }

        // アプリランチャーは一覧を差し替えて出す。開いている間はそちらが対象。
        //
        // **ここを通さないとアプリ一覧が送られない。**以前は表示を合わせるたびに一覧を
        // 作り直しており、その巻き添えで送られていた（作り直しをやめた時点で
        // 動かなくなった）。3 つの一覧のうちここだけ明示の経路が無かった。
        if (_viewModel.IsLauncherOpen)
        {
            if (AppList.SelectedIndex != _viewModel.SelectedIndex)
            {
                AppList.SelectedIndex = _viewModel.SelectedIndex;
            }

            if (_viewModel.SelectedIndex >= 0 && _viewModel.SelectedIndex < _appRows.Count)
            {
                AppList.ScrollIntoView(_appRows[_viewModel.SelectedIndex]);
            }

            return;
        }

        // お気に入りも一覧の差し替え。作り直しをやめたので、
        // 選択に追随して送る経路をここに持つ（ランチャーと同じ）。
        if (_viewModel.IsFavoritesOpen)
        {
            if (FavoritesList.SelectedIndex != _viewModel.SelectedIndex)
            {
                FavoritesList.SelectedIndex = _viewModel.SelectedIndex;
            }

            if (_viewModel.SelectedIndex >= 0 && _viewModel.SelectedIndex < _favoriteRows.Count)
            {
                FavoritesList.ScrollIntoView(_favoriteRows[_viewModel.SelectedIndex]);
            }

            return;
        }

        if (ResultList.SelectedIndex != _viewModel.SelectedIndex)
        {
            ResultList.SelectedIndex = _viewModel.SelectedIndex;
        }

        if (_viewModel.SelectedItem is { } item)
        {
            ResultList.ScrollIntoView(item);
        }
    }

    private static KeyModifiers GetModifiers()
    {
        var modifiers = KeyModifiers.None;

        if (IsDown(VirtualKey.Control))
        {
            modifiers |= KeyModifiers.Control;
        }

        if (IsDown(VirtualKey.Menu))
        {
            modifiers |= KeyModifiers.Alt;
        }

        if (IsDown(VirtualKey.Shift))
        {
            modifiers |= KeyModifiers.Shift;
        }

        return modifiers;

        static bool IsDown(VirtualKey key) =>
            Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(key)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
    }

    /// <summary>表示状態に合わせて表示を切り替える。</summary>
    /// <remarks>
    /// 一覧の更新中は何もしない。1 回の検索で変更通知が何度も出るため、そのつど描き直すと
    /// 選択が外れた中間状態が表示に出てしまう。終わりに <see cref="OnResultsUpdated"/> が
    /// 1 回だけ呼ぶ。
    /// </remarks>
    private void UpdateVisualState()
    {
        if (_isUpdatingResults)
        {
            return;
        }

        SyncDetailPanel();
        SyncFolderPanel();
        SyncLauncher();
        SyncFavorites();

        SyncModeIcon();

        HintBar.IsOpen = _viewModel.Hint is not null;
        HintBar.Message = _viewModel.Hint ?? string.Empty;

        // 「開く」の待機表示。文字は出さず、読み上げにだけ名前を渡す。
        OpenProgress.Visibility = _viewModel.IsOpenProgressVisible
            ? Visibility.Visible
            : Visibility.Collapsed;

        // **どちらも出ていなければ入れ物ごと畳む**。畳まないと、高さ 0 でも
        // `Margin` のぶんだけ余白が残る。
        HintArea.Visibility = HintBar.IsOpen || _viewModel.IsOpenProgressVisible
            ? Visibility.Visible
            : Visibility.Collapsed;

        StatusText.Text = _viewModel.StatusMessage ?? string.Empty;
        StatusText.Visibility = _viewModel.StatusMessage is null ? Visibility.Collapsed : Visibility.Visible;

        if (_viewModel.IsFolderPanelOpen)
        {
            if (FolderList.SelectedIndex != _viewModel.SelectedIndex
                && _viewModel.SelectedIndex < _folderRows.Count)
            {
                FolderList.SelectedIndex = _viewModel.SelectedIndex;
            }
        }
        else if (_viewModel.IsLauncherOpen)
        {
            if (AppList.SelectedIndex != _viewModel.SelectedIndex
                && _viewModel.SelectedIndex < _appRows.Count)
            {
                AppList.SelectedIndex = _viewModel.SelectedIndex;
            }
        }
        else if (ResultList.SelectedIndex != _viewModel.SelectedIndex
            && _viewModel.SelectedIndex < _viewModel.Results.Count)
        {
            ResultList.SelectedIndex = _viewModel.SelectedIndex;
        }
    }

    // ---- フォルダパネル----

    /// <summary>フォルダパネルの行。</summary>
    private readonly ObservableCollection<FolderEntry> _folderRows = [];

    private bool _isFolderPanelShown;

    /// <summary>ダブルクリックは <c>Enter</c> と同じ動作。</summary>
    private void OnFolderRowDoubleTapped(object sender, DoubleTappedRoutedEventArgs e) =>
        _ = _viewModel.ActivateFolderRowAsync();

    // ---- パスの左のツールバー----
    //
    // **キーと同じ入口を通す。**別の経路を作ると、片方だけ直したときに動きが食い違う。
    // 押せる／押せないは RenderFolderPanel が IsEnabled で反映する。

    private void OnFolderBackClick(object sender, RoutedEventArgs e) =>
        _ = _viewModel.GoFolderBackAsync();

    private void OnFolderForwardClick(object sender, RoutedEventArgs e) =>
        _ = _viewModel.GoFolderForwardAsync();

    private void OnFolderUpClick(object sender, RoutedEventArgs e) =>
        _ = _viewModel.GoFolderUpAsync();

    private void OnFolderCopyPathClick(object sender, RoutedEventArgs e) =>
        _viewModel.CopyFolderPath();

    /// <summary>
    /// **いま表示している階層**をエクスプローラーで開く。
    /// </summary>
    /// <remarks><c>Ctrl+Enter</c>（選択している行）とは対象が違う。</remarks>
    private void OnFolderOpenExplorerClick(object sender, RoutedEventArgs e) =>
        _ = _viewModel.OpenCurrentFolderInExplorerAsync();

    private void OnFolderSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FolderList.SelectedIndex >= 0)
        {
            _viewModel.SelectedIndex = FolderList.SelectedIndex;
        }
    }

    /// <summary>
    /// フォルダパネルの行が実体化した時点で、名前・日時・番号・アイコンを差し込む。
    /// </summary>
    /// <remarks>
    /// <para>
    /// アイコンは拡張子から引く（<c>SHGFI_USEFILEATTRIBUTES</c>）。
    /// **実ファイルへは触れない。**列挙で得た情報だけで済ませる方針を、
    /// 表示側でも崩さない。
    /// </para>
    /// <para>
    /// 番号は行の**位置**に依るため <c>x:Bind</c> では表せない。**先頭の実項目が 1 番目**
    /// なので、一覧と同じ <c>RowPresentation.PositionLabel</c> をそのまま使える。
    /// </para>
    /// </remarks>
    private void OnFolderContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            return;
        }

        RequestMoreFolderRowsIfLastRealized(args.ItemIndex);

        if (args.ItemContainer.ContentTemplateRoot is not Grid root || args.Item is not FolderEntry row)
        {
            return;
        }

        if (root.FindName("FolderNameText") is TextBlock nameText)
        {
            nameText.Text = row.Name;
        }

        if (root.FindName("FolderDateText") is TextBlock dateText)
        {
            dateText.Text = RowPresentation.LastUsedText(row.ModifiedAt);
        }

        if (root.FindName("FolderSizeText") is TextBlock sizeText)
        {
            // フォルダは空欄。0 バイトのファイルとは区別が付く。
            sizeText.Text = RowPresentation.CompactSize(row.SizeBytes);
        }

        if (root.FindName("FolderPositionText") is TextBlock positionText)
        {
            positionText.Text = RowPresentation.PositionLabel(args.ItemIndex);
        }

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            root, FolderAutomationName(row, args.ItemIndex));

        if (_iconProvider is null || root.FindName("FolderIconImage") is not Image image)
        {
            return;
        }

        var icon = row.IsFolder
            ? _iconProvider.GetForFolder()
            : _iconProvider.GetForExtension(Spellbook.Core.Text.TextNormalizer.GetExtension(row.Path));

        image.Source = icon is null ? null : RowPresentation.ToWriteableBitmap(icon);
    }

    /// <summary>読み上げ名。画面の並び（名前 → 日時 → サイズ → 番号）に合わせる。</summary>
    private static string FolderAutomationName(FolderEntry row, int itemIndex)
    {
        var position = RowPresentation.PositionLabel(itemIndex);

        var body = $"{row.Name}、{RowPresentation.LastUsedText(row.ModifiedAt)}";

        // フォルダは大きさを持たない。読み上げでも触れない。
        if (RowPresentation.CompactSize(row.SizeBytes) is { Length: > 0 } size)
        {
            body += $"、{size}";
        }

        return position.Length == 0 ? body : $"{body}、{position}";
    }

    /// <summary>
    /// 末尾の行が実体化したら次のページを出す。
    /// </summary>
    /// <remarks>
    /// 契機は結果一覧と同じ（<see cref="RequestMoreIfLastRealized"/>）。スクロール位置を
    /// 使うと、一覧が画面に収まっているうちは通知が来ず 16 件目へ到達できない。
    /// **ここでの追加読み込みはディスクへ触れない**（列挙済みの配列から出す件数を増やすだけ）。
    /// </remarks>
    private void RequestMoreFolderRowsIfLastRealized(int itemIndex)
    {
        if (itemIndex < _folderRows.Count - 1 || !_viewModel.FolderHasMore)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_viewModel.LoadMoreFolderRows())
            {
                RebuildFolderRows();
            }
        });
    }

    /// <summary>
    /// フォルダパネルの表示を ViewModel へ合わせる。
    /// </summary>
    /// <remarks>
    /// 詳細パネルと同じく、右から重ねて出す。一覧は入れ替えない。
    /// </remarks>
    private void SyncFolderPanel()
    {
        var open = _viewModel.IsFolderPanelOpen;


        if (open)
        {
            RenderFolderPanel();
        }

        if (open == _isFolderPanelShown)
        {
            return;
        }

        _isFolderPanelShown = open;

        // **左から出して左へ引っ込める**。`Ctrl+←` の向きに合わせる。
        if (open)
        {
            FolderPanel.Visibility = Visibility.Visible;
            SlidePanel(FolderTransform, FolderPanel, from: -FolderPanel.Width, to: 0);
        }
        else
        {
            _folderRows.Clear();
            SlidePanel(
                FolderTransform,
                FolderPanel,
                from: 0,
                to: -FolderPanel.Width,
                hideWhenDone: () => !_isFolderPanelShown);
        }
    }

    /// <summary>ヘッダ・進捗・一覧・空表示・キーの案内を書き換える。</summary>
    private void RenderFolderPanel()
    {
        var loading = _viewModel.FolderStatus == FolderPanelStatus.Loading;

        FolderProgress.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;

        // パスは常に出す。**読み込み中でも、どこを読んでいるかが分かる必要がある。**
        FolderHeaderText.Text = FolderHeaderFor(_viewModel.FolderPath);

        // ツールバーの押せる／押せない。**消さずに淡くする。**
        // 消すと残りが左へ詰まり、同じボタンが押すたびに違う場所へ来る。
        FolderBackButton.IsEnabled = _viewModel.CanGoFolderBack;
        FolderForwardButton.IsEnabled = _viewModel.CanGoFolderForward;
        FolderUpButton.IsEnabled = _viewModel.CanGoFolderUp;
        FolderCopyPathButton.IsEnabled = _viewModel.CanUseFolderPath;
        FolderOpenExplorerButton.IsEnabled = _viewModel.CanUseFolderPath;

        // 件数はフッターの左。読み込み中はそこへ進捗を出し、
        // パスをコピーした直後は 3 秒だけ知らせが枠を借りる。
        FolderCountText.Text = _viewModel.FolderNotice
            ?? (loading
                ? Messages.FolderLoading(_viewModel.FolderLoadedCount)
                : Messages.FolderCount(_viewModel.FolderVisibleCount));

        FolderKeyHintText.Text = loading

            // 遅い場所へ入ってしまったときに、待たずに抜ける手段を出しておく。
            ? "Esc 中止して閉じる　Alt+← 中止して戻る"
            : "Alt+↑ 親へ　Enter 開く　Ctrl+Enter エクスプローラー　Ctrl+Shift+C 階層のパス　Ctrl+Alt+C 選択のパス　Alt+← 戻る　Esc 閉じる";

        var message = _viewModel.FolderStatus switch
        {
            FolderPanelStatus.Empty => Messages.FolderEmpty,
            FolderPanelStatus.NoMatches => Messages.NoFolderMatches,
            FolderPanelStatus.Failed => Messages.FolderUnavailable,
            _ => null,
        };

        FolderEmptyText.Text = message ?? string.Empty;
        FolderEmptyText.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        FolderList.Visibility = message is null ? Visibility.Visible : Visibility.Collapsed;

        RebuildFolderRows();
    }

    /// <summary>上部に出すパス。省略は一覧と同じ規則（要件）。</summary>
    private string FolderHeaderFor(string path)
    {
        if (path.Length == 0)
        {
            return string.Empty;
        }

        // ヘッダはパネルの幅いっぱいを使える。収まらない分は TextTrimming が引き受ける。
        var width = Math.Max(0, FolderPanel.Width - FolderHeaderReservedWidth);

        return PathEllipsizerForHeader(path, width);
    }

    /// <summary>
    /// 左右の余白とツールバーのぶん、パスに使える幅から差し引く。
    /// </summary>
    /// <remarks>
    /// 件数をフッターへ移したので、そのぶんは差し引かない。
    /// **ツールバーは 28 × 5 とその間隔 4 × 4、区切り線と左右の余白で約 190。**
    /// ボタンの寸法を変えたらここも直すこと。差が出ると省略の見積もりが外れる。
    /// </remarks>
    private const double FolderHeaderReservedWidth = 190;

    private static string PathEllipsizerForHeader(string path, double width) =>
        width <= 0 ? path : RowPresentation.EllipsizedFullPath(path, width, FolderHeaderFontSize);

    /// <summary>
    /// ヘッダの文字寸法。<c>MainWindow.xaml</c> の <c>FolderHeaderText</c> と揃える。
    /// </summary>
    /// <remarks>
    /// **XAML の値を変えたらここも変えること。**大きいままにすると必要以上に省略され、
    /// 小さいままにすると収まらない。9.333 px = 7 pt。
    /// </remarks>
    private const double FolderHeaderFontSize = 9.333;

    /// <summary>
    /// 一覧の中身を ViewModel へ合わせる。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **中身が同じなら作り直さない。**<see cref="UpdateVisualState"/> は
    /// <c>PropertyChanged</c> のたびに走るので、**選択が 1 つ動いただけでもここへ来る。**
    /// 毎回入れ替えると行の実体が捨てられ、<c>ScrollViewer</c> の位置が先頭へ戻る。
    /// そのうえで選択行まで送り直すため、**上下キーを押すたびに一覧が飛ぶ**（実機で確認）。
    /// </para>
    /// <para>
    /// 送るのは中身が変わったときだけにする。選択だけが動いたときは、
    /// <see cref="SyncSelectionToList"/> が最小限だけ送る（見えていれば動かさない）。
    /// </para>
    /// </remarks>
    private void RebuildFolderRows()
    {
        if (FolderList.ItemsSource is null)
        {
            FolderList.ItemsSource = _folderRows;
        }

        if (!FolderRowsChanged())
        {
            SyncFolderSelection(scrollIntoView: false);
            return;
        }

        _folderRows.Clear();
        foreach (var row in _viewModel.FolderRows)
        {
            _folderRows.Add(row);
        }

        SyncFolderSelection(scrollIntoView: true);
    }

    /// <summary>
    /// 一覧の中身が入れ替わったか。
    /// </summary>
    /// <remarks>
    /// <c>FolderEntry</c> は ViewModel が作り直したときだけ別の実体になるので、
    /// 並びと実体の照合で足りる（値の比較は要らない）。
    /// </remarks>
    private bool FolderRowsChanged()
    {
        if (_folderRows.Count != _viewModel.FolderRows.Count)
        {
            return true;
        }

        for (var i = 0; i < _folderRows.Count; i++)
        {
            if (!ReferenceEquals(_folderRows[i], _viewModel.FolderRows[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 選択を一覧へ合わせる。
    /// </summary>
    /// <param name="scrollIntoView">
    /// 選んだ行まで送るか。**中身を入れ替えたときだけ <c>true</c>。**上がった先で元いた
    /// フォルダが 16 件目以降にいることがあり、選ぶだけでは画面の外に隠れる。
    /// </param>
    private void SyncFolderSelection(bool scrollIntoView)
    {
        if (_viewModel.SelectedIndex < 0 || _viewModel.SelectedIndex >= _folderRows.Count)
        {
            return;
        }

        if (FolderList.SelectedIndex != _viewModel.SelectedIndex)
        {
            FolderList.SelectedIndex = _viewModel.SelectedIndex;
        }

        if (!scrollIntoView)
        {
            return;
        }

        // 次の番へ回すのは、いま行を入れ替えたばかりで**まだ配置が済んでいない**ため。
        // この場で呼ぶと、位置の分かっていない行へ送ろうとして何も起きない。
        var target = _folderRows[_viewModel.SelectedIndex];
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_viewModel.IsFolderPanelOpen && _folderRows.Contains(target))
            {
                FolderList.ScrollIntoView(target);
            }
        });
    }

    // ---- 詳細パネル----

    /// <summary>パネルが覆う割合。残る 20% に一覧の左端が見える。</summary>
    private const double DetailPanelWidthRatio = 0.8;

    /// <summary>左端に敷く影の幅。パネルの外側に出るぶん、幅の計算に足す。</summary>
    private const double DetailShadowWidth = 12;

    /// <summary>出入りにかける時間。</summary>
    private static readonly TimeSpan DetailPanelSlide = TimeSpan.FromMilliseconds(150);

    /// <summary>`↑` `↓` 1 回のスクロール量。1 行分に相当させる。</summary>
    private const double DetailScrollStep = 48;

    private bool _isDetailShown;

    /// <summary>
    /// 幅は一覧の 80%。ウィンドウはリサイズできるので実行時に入れる。
    /// </summary>
    private void OnContentAreaSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // 覆うのは 80%。影はその外側に出るので、入れ物の幅には足しておく。
        DetailPanel.Width = (e.NewSize.Width * DetailPanelWidthRatio) + DetailShadowWidth;

        // フォルダパネルは全幅。影も無いので、影のぶんを足さない。
        FolderPanel.Width = e.NewSize.Width;

        // 閉じているときは右へ寄せたままにする。次に開くときの開始位置になる。
        if (!_isDetailShown)
        {
            DetailTransform.X = DetailPanel.Width;
        }

        // 閉じているときは**左**へ寄せたままにする。次に開くときの開始位置になる。
        if (!_isFolderPanelShown)
        {
            FolderTransform.X = -FolderPanel.Width;
        }
    }

    /// <summary>ViewModel の状態へ表示を合わせる。</summary>
    private void SyncDetailPanel()
    {
        if (_viewModel.IsDetailOpen == _isDetailShown)
        {
            // 開いたままで中身だけ変わった場合（存在確認が返った）。
            if (_isDetailShown)
            {
                RenderDetail();
            }

            return;
        }

        _isDetailShown = _viewModel.IsDetailOpen;

        if (_isDetailShown)
        {
            RenderDetail();
            DetailPanel.Visibility = Visibility.Visible;
            SlideDetail(from: DetailPanel.Width, to: 0);
        }
        else
        {
            SlideDetail(from: 0, to: DetailPanel.Width, hideWhenDone: true);
        }
    }

    /// <summary>
    /// 横へスライドさせる。
    /// </summary>
    /// <remarks>
    /// <c>TranslateTransform</c> の動きはコンポジタ側で処理されるため、UI スレッドの負荷に
    /// 左右されない。**OS の「アニメーションを表示する」が無効なら動かさない。**
    /// アクセシビリティの設定なので尊重する。
    /// </remarks>
    private void SlideDetail(double from, double to, bool hideWhenDone = false) =>
        SlidePanel(
            DetailTransform,
            DetailPanel,
            from,
            to,
            hideWhenDone ? () => !_isDetailShown : null);

    /// <summary>
    /// パネルを横へスライドさせる。詳細パネルとフォルダパネルで共有する。
    /// </summary>
    /// <param name="hideWhenDone">
    /// 閉じ終えた後に畳むかの判定。**動いている間に開き直された場合は畳まない**ため、
    /// 真偽値ではなく完了時に評価する述語で受ける。
    /// </param>
    private static void SlidePanel(
        Microsoft.UI.Xaml.Media.TranslateTransform transform,
        FrameworkElement panel,
        double from,
        double to,
        Func<bool>? hideWhenDone = null)
    {
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            transform.X = to;
            if (hideWhenDone?.Invoke() == true)
            {
                panel.Visibility = Visibility.Collapsed;
            }

            return;
        }

        var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(DetailPanelSlide),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase
            {
                EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut,
            },
        };

        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        storyboard.Children.Add(animation);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, transform);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, "X");

        if (hideWhenDone is not null)
        {
            storyboard.Completed += (_, _) =>
            {
                // 閉じ終えてから畳む。途中で消すと最後まで見えない。
                if (hideWhenDone())
                {
                    panel.Visibility = Visibility.Collapsed;
                }
            };
        }

        storyboard.Begin();
    }

    private void ScrollDetail(int direction) =>
        DetailScroll.ChangeView(
            null,
            DetailScroll.VerticalOffset + (direction * DetailScrollStep),
            null,
            disableAnimation: false);

    /// <summary>いま描いている対象。差し替えかどうかの判定に使う。</summary>
    private Spellbook.Core.Domain.TargetDetail? _renderedDetail;

    /// <summary>
    /// パネルの中身を作り直す。
    /// </summary>
    /// <remarks>
    /// スクロール位置は**別の対象へ差し替えたときだけ**先頭へ戻す。同じ対象の描き直し
    /// （存在確認が返って状態とサイズが埋まる）で戻すと、読んでいる途中に引き戻される。
    /// </remarks>
    private void RenderDetail()
    {
        var isNewTarget = !ReferenceEquals(_renderedDetail, _viewModel.Detail);
        var offset = DetailScroll.VerticalOffset;

        DetailContent.Children.Clear();
        _renderedDetail = _viewModel.Detail;

        if (_viewModel.Detail is not { } detail)
        {
            return;
        }

        foreach (var element in DetailPresentation.Build(
                     detail, _viewModel.DetailInspection, _viewModel.DetailHiddenBy))
        {
            DetailContent.Children.Add(element);
        }

        SyncHideActions();

        if (isNewTarget)
        {
            DetailScroll.ChangeView(null, 0, null, disableAnimation: true);
            return;
        }

        // 位置を戻すには、入れ替えた中身の大きさが確定している必要がある。
        DetailContent.UpdateLayout();
        DetailScroll.ChangeView(null, offset, null, disableAnimation: true);
    }

    /// <summary>
    /// フッターの非表示ボタンを、いまの状態で入れ替える。
    /// </summary>
    /// <remarks>
    /// 非表示のときに追加のボタンを出さないのは、隠れているものをさらに隠す操作に
    /// 意味が無く、押し間違いの元になるため。
    /// </remarks>
    private void SyncHideActions()
    {
        DetailHideActions.Visibility = _viewModel.CanHideDetail ? Visibility.Visible : Visibility.Collapsed;
        UnhideButton.Visibility = _viewModel.CanUnhideDetail ? Visibility.Visible : Visibility.Collapsed;

        // ルート直下の対象では親フォルダがドライブ全体になる。押す前に分かるようにする。
        if (_viewModel.DetailParentPath is { } parent)
        {
            HideParentButton.IsEnabled = true;
            ToolTipService.SetToolTip(HideParentButton, $"{parent} の配下すべてを非表示にします");
        }
        else
        {
            // ルート自身には親が無い。押せる見た目のまま空振りさせない。
            HideParentButton.IsEnabled = false;
            ToolTipService.SetToolTip(HideParentButton, "この対象には親フォルダがありません");
        }

        if (_viewModel.DetailHiddenBy is { } rule)
        {
            ToolTipService.SetToolTip(
                UnhideButton,
                rule.Scope == HiddenScope.Subtree
                    ? $"{rule.Path} の配下すべてを表示に戻します"
                    : $"{rule.Path} を表示に戻します");
        }
    }

    private async void OnHideTargetClick(object sender, RoutedEventArgs e) =>
        await _viewModel.HideDetailTargetAsync().ConfigureAwait(true);

    private async void OnHideParentClick(object sender, RoutedEventArgs e) =>
        await _viewModel.HideDetailParentAsync().ConfigureAwait(true);

    private async void OnUnhideClick(object sender, RoutedEventArgs e) =>
        await _viewModel.UnhideDetailAsync().ConfigureAwait(true);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT point);
}
