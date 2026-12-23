using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Spellbook.App.ViewModels;
using Spellbook.Core.Settings;
using Windows.Storage.Pickers;
using Windows.System;

namespace Spellbook.App;

/// <summary>
/// 設定画面。メイン画面とは別ウィンドウでモーダルにしない。
/// </summary>
/// <remarks>
/// 開いている間はメイン画面の自動非表示を抑止する。抑止は呼び出し側（<c>App</c>）の責務。
/// 変更は即時保存する。
/// </remarks>
public sealed partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;

    /// <summary>キー入力の取り込み中に、どの操作を対象にしているか。<c>null</c> なら取り込み中でない。</summary>
    private string? _capturingOperation;
    private bool _capturingGlobal;
    private bool _suppressToggle;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

        InitializeComponent();

        // テーマの選択肢は ThemeCatalog の並びで入れる。Refresh より先に置く。
        foreach (var entry in ThemeCatalog.All)
        {
            ThemeChoices.Items.Add(entry.DisplayName);
        }

        Title = "Spellbook の設定";
        ResizeToDefault();
        WindowChrome.Apply(this);

        _viewModel.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Refresh);
        Content.KeyDown += OnKeyDown;

        // 開いたときは「全般」から。`SelectionChanged` が右の表示を合わせる。
        SectionList.SelectedIndex = 0;

        VersionText.Text = $"バージョン {SettingsViewModel.VersionText}";
        InAppList.ItemsSource = _inAppRows;

        Refresh();
    }

    /// <summary>
    /// サイドバーで選んだ節だけを出す。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **並びはサイドバーと同じ順**にする。項目を足すときは XAML の <c>ListView</c> と
    /// この配列の両方へ、同じ位置で足す。ずれると別の節が出る。
    /// </para>
    /// <para>
    /// 節そのものを作り直さず <c>Visibility</c> だけを切り替えるのは、入力中のキー待ち
    /// （<c>CaptureHint</c>）や走査中のボタンの状態を、節を移っても保つため。
    /// </para>
    /// </remarks>
    private void OnSectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var sections = new[]
        {
            GeneralSection,
            ThemeSection,
            HotkeySection,
            RecentFilesSection,
            FavoritesSection,
            AppListSection,
            FolderPanelSection,
            DataSection,
        };

        // 選択を外せない（`SelectionMode="Single"` の一覧を空にする経路が無い）ので、
        // 範囲外は起こらない。それでも黙って全部畳まないよう、先頭へ倒す。
        var index = SectionList.SelectedIndex;
        if (index < 0 || index >= sections.Length)
        {
            index = 0;
        }

        for (var i = 0; i < sections.Length; i++)
        {
            sections[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>
    /// 既定のサイズにする。指定しないとモニタいっぱいに開く。
    /// あわせてタイトルバーのボタンを「閉じる」だけにする。
    /// </summary>
    private void ResizeToDefault()
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(handle);
        var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId);

        if (appWindow.GetOverlappedPresenter() is { } presenter)
        {
            // 最小化・最大化の両方を落とすとボタン自体が消え、閉じるだけが残る。
            // 片方だけ落とすと無効状態で表示され続けるので、必ず両方を落とす。
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
        }

        // サイドバー（200）のぶん横へ広げ、1 節しか出さなくなったぶん縦を詰める。
        appWindow.Resize(new Windows.Graphics.SizeInt32(
            RowPresentation.ScaleForWindow(handle, 940),
            RowPresentation.ScaleForWindow(handle, 640)));

        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
            windowId, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);

        if (area is not null)
        {
            appWindow.Move(new Windows.Graphics.PointInt32(
                area.WorkArea.X + ((area.WorkArea.Width - appWindow.Size.Width) / 2),
                area.WorkArea.Y + ((area.WorkArea.Height - appWindow.Size.Height) / 2)));
        }
    }

    /// <summary>ウィンドウを閉じた。メイン画面の抑止を解除する側が購読する。</summary>
    public event Action? ClosedByUser;

    /// <summary>ショートカットの変更。メイン画面の <see cref="KeyRouter"/> を作り直させる。</summary>
    public event Action<HotkeySettings>? HotkeysChanged;

    private readonly ObservableCollection<InAppRow> _inAppRows = [];

    private void Refresh()
    {
        _suppressToggle = true;
        LaunchAtLoginCheck.IsChecked = _viewModel.LaunchAtLogin;
        FilesOnlyCheck.IsChecked = _viewModel.FilesOnlyByDefault;
        SearchFullPathCheck.IsChecked = _viewModel.SearchFullPath;
        KeepSearchTextCheck.IsChecked = _viewModel.KeepSearchTextOnReopen;
        ClearWithEscapeCheck.IsChecked = _viewModel.ClearSearchTextWithEscape;
        ShowHiddenFolderItemsCheck.IsChecked = _viewModel.ShowHiddenFolderItems;
        KeepFolderLocationCheck.IsChecked = _viewModel.KeepFolderLocation;
        MatchTagsWithoutHashCheck.IsChecked = _viewModel.MatchTagsWithoutHash;

        // 並びは AppMode の宣言順（RecentFiles / Apps / Favorites）と揃えてある。
        DefaultModeCombo.SelectedIndex = (int)_viewModel.DefaultMode;

        // 並びは ThemeCatalog と揃えてある。
        ThemeChoices.SelectedIndex = ThemeCatalog.IndexOf(_viewModel.Theme);

        ResetTimerCheck.IsChecked = _viewModel.ResetTimerEnabled;

        // 1 分が添字 0。分数と添字がずれないよう、下限を引いて対応させる。
        ResetTimerMinutesCombo.SelectedIndex =
            _viewModel.ResetTimerMinutes - GeneralSettings.MinimumResetTimerMinutes;
        ResetTimerMinutesCombo.IsEnabled = _viewModel.ResetTimerEnabled;
        _suppressToggle = false;

        GlobalHotkeyBox.Text = _viewModel.GlobalHotkey;
        ImportButton.IsEnabled = _viewModel.CanImport;

        _inAppRows.Clear();
        foreach (var (name, key) in _viewModel.Settings.Hotkeys.InAppEntries())
        {
            _inAppRows.Add(new InAppRow(name, SettingsViewModel.DisplayNameOf(name), key, CanChange: true));
        }

        // 変更不可の操作も表示はする。現在のキーを見せるだけ。
        foreach (var (displayName, key) in new[]
                 {
                     ("選択を上へ", "Up"),
                     ("選択を下へ", "Down"),
                     ("上から N 番目を開く", "Alt+1 〜 Alt+5"),
                     ("フォーカス移動", "Tab"),
                     ("ウィンドウを閉じる（OS）", "Alt+F4"),
                 })
        {
            _inAppRows.Add(new InAppRow(displayName, displayName, key, CanChange: false));
        }

        StatusText.Text = _viewModel.StatusMessage ?? string.Empty;
        StatusText.Visibility = _viewModel.StatusMessage is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnLaunchAtLoginChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressToggle)
        {
            _viewModel.LaunchAtLogin = LaunchAtLoginCheck.IsChecked == true;
        }
    }

    private void OnFilesOnlyChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressToggle)
        {
            _viewModel.FilesOnlyByDefault = FilesOnlyCheck.IsChecked == true;
        }
    }

    private void OnSearchFullPathChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressToggle)
        {
            _viewModel.SearchFullPath = SearchFullPathCheck.IsChecked == true;
        }
    }

    private void OnKeepSearchTextChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressToggle)
        {
            _viewModel.KeepSearchTextOnReopen = KeepSearchTextCheck.IsChecked == true;
        }
    }

    private void OnClearWithEscapeChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressToggle)
        {
            _viewModel.ClearSearchTextWithEscape = ClearWithEscapeCheck.IsChecked == true;
        }
    }

    /// <summary>
    /// 既定モードの選択が変わった。
    /// </summary>
    /// <remarks>
    /// **`ComboBox` の並びと <see cref="AppMode"/> の宣言順を対応させている。**
    /// 項目を足すときは両方を同じ順で直す。範囲外は無視して現在値を保つ。
    /// </remarks>
    private void OnDefaultModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressToggle || !Enum.IsDefined((AppMode)DefaultModeCombo.SelectedIndex))
        {
            return;
        }

        _viewModel.DefaultMode = (AppMode)DefaultModeCombo.SelectedIndex;
    }

    /// <summary>テーマ。</summary>
    /// <remarks>
    /// **選択肢の並びは <see cref="ThemeCatalog.All"/> と対応させている**（コンストラクターで入れる）。
    /// 範囲外は無視して現在値を保つ。当てるのは <c>App</c> なので、ここでは知らせるだけ。
    /// </remarks>
    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        var index = ThemeChoices.SelectedIndex;
        if (_suppressToggle || index < 0 || index >= ThemeCatalog.All.Count)
        {
            return;
        }

        _viewModel.Theme = ThemeCatalog.All[index].Theme;
        ThemeSelected?.Invoke(_viewModel.Theme);
    }

    /// <summary>配色が変わった。開いているウィンドウすべてへ当てる側が購読する。</summary>
    public event Action<AppTheme>? ThemeSelected;

    /// <summary>
    /// 外（メニュー）から配色を選ぶ。
    /// </summary>
    /// <remarks>
    /// **選択肢を動かして、利用者が選んだときと同じ経路を通す。**保存と
    /// <see cref="ThemeSelected"/> は <see cref="OnThemeChanged"/> が受け持つので、
    /// 開いている設定画面の表示とファイルの値が食い違わない。
    /// </remarks>
    public void SelectTheme(AppTheme theme) => ThemeChoices.SelectedIndex = ThemeCatalog.IndexOf(theme);

    /// <summary>初期化タイマーの有効・無効。</summary>
    /// <remarks>オフのあいだは分数のプルダウンを**消さずに淡くする**。</remarks>
    private void OnResetTimerChanged(object sender, RoutedEventArgs e)
    {
        var enabled = ResetTimerCheck.IsChecked == true;
        ResetTimerMinutesCombo.IsEnabled = enabled;

        if (!_suppressToggle)
        {
            _viewModel.ResetTimerEnabled = enabled;
        }
    }

    /// <summary>初期化までの分数（1〜5）。添字 0 が 1 分。</summary>
    private void OnResetTimerMinutesChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressToggle || ResetTimerMinutesCombo.SelectedIndex < 0)
        {
            return;
        }

        _viewModel.ResetTimerMinutes =
            ResetTimerMinutesCombo.SelectedIndex + GeneralSettings.MinimumResetTimerMinutes;
    }

    private void OnShowHiddenFolderItemsChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressToggle)
        {
            _viewModel.ShowHiddenFolderItems = ShowHiddenFolderItemsCheck.IsChecked == true;
        }
    }

    private void OnKeepFolderLocationChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressToggle)
        {
            _viewModel.KeepFolderLocation = KeepFolderLocationCheck.IsChecked == true;
        }
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (!_suppressToggle)
        {
            _viewModel.MatchTagsWithoutHash = MatchTagsWithoutHashCheck.IsChecked == true;
        }
    }

    // ---- ショートカットの取り込み ----

    private void OnCaptureGlobal(object sender, RoutedEventArgs e)
    {
        _capturingGlobal = true;
        _capturingOperation = null;
        CaptureHint.Visibility = Visibility.Visible;
    }

    private void OnCaptureInApp(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string name })
        {
            _capturingGlobal = false;
            _capturingOperation = name;
            CaptureHint.Visibility = Visibility.Visible;
        }
    }

    private void OnResetGlobal(object sender, RoutedEventArgs e)
    {
        _viewModel.ResetGlobalHotkeyToDefault();
        Refresh();
    }

    /// <summary>
    /// 押されたキーの組み合わせをそのまま取り込む。
    /// </summary>
    /// <remarks>登録に失敗した組み合わせは理由を表示し、直前の設定へ戻す。</remarks>
    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_capturingGlobal && _capturingOperation is null)
        {
            return;
        }

        // 修飾キー単独の押下は確定させない。
        if (e.Key is VirtualKey.Control or VirtualKey.Menu or VirtualKey.Shift
            or VirtualKey.LeftWindows or VirtualKey.RightWindows)
        {
            return;
        }

        e.Handled = true;

        if (e.Key == VirtualKey.Escape)
        {
            StopCapture();
            return;
        }

        var gesture = new KeyGesture(GetModifiers(), (uint)e.Key);
        var text = HotKeyText.Format(gesture);

        _ = _capturingGlobal
            ? _viewModel.SetGlobalHotkey(text)
            : _viewModel.SetInAppHotkey(_capturingOperation!, text);

        StopCapture();
        Refresh();
        HotkeysChanged?.Invoke(_viewModel.Settings.Hotkeys);
    }

    private void StopCapture()
    {
        _capturingGlobal = false;
        _capturingOperation = null;
        CaptureHint.Visibility = Visibility.Collapsed;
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

    // ---- データ ----

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker { SuggestedFileName = SettingsViewModel.DefaultExportFileName };
        picker.FileTypeChoices.Add("CSV", WinRTStringList.Of(".csv"));
        InitializeWithWindow(picker);

        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        // インポート中も UI をブロックしない。
        Progress.Visibility = Visibility.Visible;
        try
        {
            await _viewModel.ExportAsync(file.Path);
        }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            Refresh();
        }
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".csv");
        InitializeWithWindow(picker);

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        Progress.Visibility = Visibility.Visible;
        try
        {
            await _viewModel.ImportAsync(file.Path);
        }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            Refresh();
        }
    }

    private void OnOpenLogFolder(object sender, RoutedEventArgs e)
    {
        _viewModel.OpenLogFolder();
        Refresh();
    }

    // ---- 設定のバックアップと復元----

    private async void OnBackupSettings(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker { SuggestedFileName = SettingsViewModel.DefaultBackupFileName };
        picker.FileTypeChoices.Add("JSON", WinRTStringList.Of(".json"));
        InitializeWithWindow(picker);

        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        _viewModel.BackupSettings(file.Path);
        Refresh();
    }

    /// <summary>
    /// バックアップから設定を戻す。
    /// </summary>
    /// <remarks>
    /// **先に確認を取る。**いまの設定はどこにも残らないので、押し間違えると戻せない。
    /// </remarks>
    private async void OnRestoreSettings(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".json");
        InitializeWithWindow(picker);

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "設定を復元する",
            Content = "いまの設定は上書きされ、元には戻せません。続けますか。",
            PrimaryButtonText = "復元する",
            CloseButtonText = "やめる",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await confirm.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        _viewModel.RestoreSettings(file.Path);
        Refresh();
    }

    /// <summary>
    /// アンパッケージ配布ではピッカーに親ウィンドウを教える必要がある。
    /// </summary>
    private void InitializeWithWindow(object picker)
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
    }

    internal void NotifyClosed() => ClosedByUser?.Invoke();

    /// <summary>
    /// 「非表示の指定を管理…」が押された。
    /// </summary>
    /// <remarks>
    /// ウィンドウを作るのは <c>App</c> の責務。同時に 1 つだけ開く制御をここへ持ち込むと、
    /// 設定画面を閉じたときに一覧ウィンドウが取り残される。
    /// </remarks>
    public event Action? ManageHiddenRequested;

    /// <summary>
    /// 非表示の指定の件数を出す。一覧ウィンドウを閉じた後に呼び直す。
    /// </summary>
    public void UpdateHiddenCount(long count) =>
        HiddenCountText.Text = count == 0
            ? "指定なし"
            : string.Create(System.Globalization.CultureInfo.CurrentCulture, $"現在 {count} 件");

    private void OnManageHidden(object sender, RoutedEventArgs e) => ManageHiddenRequested?.Invoke();

    // ---- お気に入り（要件「お気に入り」）----

    /// <summary>
    /// 「お気に入りを管理…」が押された。
    /// </summary>
    /// <remarks>ウィンドウを作るのは <c>App</c> の責務（非表示の指定と同じ理由）。</remarks>
    public event Action? ManageFavoritesRequested;

    /// <summary>お気に入りの件数を出す。管理ウィンドウを閉じた後に呼び直す。</summary>
    public void UpdateFavoriteCount(long count) =>
        FavoriteCountText.Text = count == 0
            ? "登録なし"
            : string.Create(System.Globalization.CultureInfo.CurrentCulture, $"現在 {count} 件");

    private void OnManageFavorites(object sender, RoutedEventArgs e) => ManageFavoritesRequested?.Invoke();

    // ---- アプリ一覧----

    /// <summary>「アプリ一覧を更新」が押された。走査は <c>App</c> が持つ ViewModel で走る。</summary>
    public event Func<Task>? ScanAppsRequested;

    /// <summary>「起動回数をリセット」が押された。</summary>
    public event Func<Task>? ResetLaunchCountsRequested;

    /// <summary>
    /// 最終更新日時と件数を出す。押す必要があるかを押す前に判断させる。
    /// </summary>
    public void UpdateAppListSummary(long count, DateTimeOffset? lastSyncedAt)
    {
        AppListSummary.Text = lastSyncedAt is { } at
            ? string.Create(
                System.Globalization.CultureInfo.CurrentCulture,
                $"/app で開くランチャーの元データ。最終更新 {at:yyyy-MM-dd HH:mm} ／ {count} 件。")
            : "/app で開くランチャーの元データ。まだ作成されていません。";
    }

    /// <summary>状態表示を出す。</summary>
    public void ShowStatus(string message)
    {
        StatusText.Text = message;
        StatusText.Visibility = Visibility.Visible;
    }

    /// <summary>走査中は押せなくする。中断と再開はしない。</summary>
    public void SetAppScanRunning(bool running)
    {
        ScanAppsButton.IsEnabled = !running && !_viewModel.IsReadOnly;
        ResetLaunchCountsButton.IsEnabled = !running && !_viewModel.IsReadOnly;
    }

    private async void OnScanApps(object sender, RoutedEventArgs e)
    {
        if (ScanAppsRequested is null)
        {
            return;
        }

        SetAppScanRunning(true);
        try
        {
            await ScanAppsRequested.Invoke();
        }
        finally
        {
            SetAppScanRunning(false);
        }
    }

    private async void OnResetLaunchCounts(object sender, RoutedEventArgs e)
    {
        if (ResetLaunchCountsRequested is null)
        {
            return;
        }

        await ResetLaunchCountsRequested.Invoke();
    }
}

/// <summary>アプリ内ショートカット 1 行分の表示（設定画面の一覧）。</summary>
public sealed record InAppRow(string Name, string DisplayName, string Key, bool CanChange);
