using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Spellbook.Data;
using Spellbook.App.ViewModels;
using Spellbook.Core.Repositories;
using Spellbook.Core.Settings;
using Spellbook.Platform.Windows;
using Spellbook.Platform.Windows.HotKeys;
using Spellbook.Platform.Windows.Icons;
using Spellbook.Platform.Windows.Settings;
using Spellbook.Platform.Windows.Sync;
using Spellbook.Platform.Windows.Tray;

namespace Spellbook.App;

/// <summary>
/// WinUI 3 のアプリケーションホスト。
/// </summary>
/// <remarks>
/// <c>IHost</c> は使わず <c>ServiceProvider</c> だけを構築する。
/// </remarks>
public partial class App : Application
{
    /// <summary>ログイン時起動で渡される引数。メイン画面を表示せず常駐だけを行う。</summary>
    public const string BackgroundArgument = "--background";

    private ServiceProvider? _services;
    private MainWindow? _mainWindow;
    private SingleInstanceGuard? _singleInstance;
    private SyncCoordinator? _sync;
    private TrayIconHost? _tray;
    private GlobalHotKey? _hotKey;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // ---- 1. 多重起動制御----
        _singleInstance = new SingleInstanceGuard();
        if (_singleInstance.TryAcquire() == SingleInstanceStatus.AlreadyRunning)
        {
            // 既存インスタンスへ表示要求を送って即座に終了する。
            _singleInstance.RequestActivation();
            _singleInstance.Dispose();
            Exit();
            return;
        }

        // ---- 2. 設定と DB を開き、DI を構築する ----
        var (services, settingsLoad, databaseOpen) = AppServices.Start();
        _services = services;

        _singleInstance.StartListening();
        _singleInstance.ActivationRequested += () => Dispatch(() => _ = ShowMainWindowAsync());

        // ---- 3. トレイ常駐----
        var messageWindow = services.GetRequiredService<MessageWindow>();
        _tray = services.GetRequiredService<TrayIconHost>();
        _tray.CommandInvoked += OnTrayCommand;
        _tray.Show();

        _hotKey = services.GetRequiredService<GlobalHotKey>();
        _hotKey.Pressed += () => Dispatch(() => _ = ShowMainWindowAsync());

        var parsed = HotKeyConversion.TryParseGlobal(settingsLoad.Settings.Hotkeys.Global, out var binding);
        HotKeyRegistrationResult? registration = null;
        if (parsed)
        {
            // 登録に失敗しても起動は継続する。トレイからは常に開ける。
            registration = _hotKey.TryRegister(binding);
        }

        var logger = services.GetRequiredService<ILogger<App>>();

        // テーマの色を差し替えられなかったら残す。画面は Windows の配色で出ている。
        ThemeApplier.ApplyFailed += (theme, ex) =>
            logger.LogWarning(ex, "テーマの色を当てられませんでした。Windows の配色で表示します。theme={Theme}", theme);
        logger.LogInformation(
            "起動しました。messageWindow=0x{Handle:X} tray={Tray} hotkey='{HotKey}' "
            + "parsed={Parsed} registered={Registered} failure={Failure} nativeError={NativeError}",
            messageWindow.Handle,
            _tray.IsVisible,
            settingsLoad.Settings.Hotkeys.Global,
            parsed,
            registration?.Succeeded,
            registration?.Failure,
            registration?.NativeErrorCode);

        foreach (var correction in settingsLoad.Corrections)
        {
            // 設定ファイルの破損と既定値へのフォールバックは Warning で残す。
            logger.LogWarning("設定を補正しました: {Key} {Reason}", correction.Key, correction.Reason);
        }

        NotifyDatabaseState(databaseOpen, logger);

        // 起動時に失敗すると、設定画面を開かないかぎり利用者は気づけない。
        // 「効かないアプリ」と受け取られる前にトレイ通知で伝える。
        if (registration is { Succeeded: false } or null)
        {
            _tray.Notify(
                "Spellbook",
                registration?.Failure == HotKeyFailure.AlreadyInUse
                    ? Messages.HotKeyRegistrationFailed
                    : $"ショートカット「{settingsLoad.Settings.Hotkeys.Global}」を登録できませんでした",
                isWarning: true);
        }

        // ---- 4. メイン画面（表示は起動経路による）----
        _mainWindow = new MainWindow(
            services.GetRequiredService<MainViewModel>(),
            settingsLoad.Settings.Hotkeys,
            settingsLoad.Settings.Window,
            services.GetRequiredService<Platform.Windows.Icons.IconProvider>());

        _mainWindow.SettingsRequested += OnSettingsRequested;

        // アイコンの右クリックメニューの「常駐を終了」。トレイの「終了」と同じ手順を通す。
        _mainWindow.ExitRequested += () => Dispatch(() => _ = ShutdownAsync());

        // アイコンの右クリックメニューの「配色」。トレイの「配色」と同じ手順を通す。
        _mainWindow.ThemeRequested += ChangeTheme;
        _mainWindow.CurrentThemeProvider = () => CurrentTheme;

        // 設定の配色を当てる。以後に開くウィンドウにも、作った直後に同じものを当てる。
        ThemeApplier.Apply(_mainWindow, settingsLoad.Settings.General.Theme);

        if (!IsBackgroundStart())
        {
            // 引数なしの起動ではメイン画面を表示する。
            _ = _mainWindow.ShowAndFocusAsync();

            // 初回起動の確認ポップアップ。メイン画面を出した後に重ねる。
            if (FirstRunPrompt.ShouldShow(settingsLoad.Settings))
            {
                _ = ShowFirstRunPromptAsync(settingsLoad.Settings);
            }
        }

        // ---- 5. バックグラウンドで全件走査----
        _sync = services.GetRequiredService<SyncCoordinator>();

        // 同期が DB を書き換えたら、次の表示に備えて先読みし直す。
        // 発火は同期のワーカースレッドなので UI スレッドへ渡す。
        _sync.EntriesChanged += () => Dispatch(() => _mainWindow?.RequestPreload());

        // スリープ復帰とロック解除で全件走査をやり直す。
        // 停止中は FileSystemWatcher がイベントを取りこぼすため、要件の
        // 「イベント取りこぼしの可能性を検知した場合」に当たる。
        // クールダウン（30 秒）は SyncCoordinator 側が見る。
        messageWindow.PowerResumed += () => _ = OnRecoveryTriggerAsync(FullScanTrigger.PowerResume);
        messageWindow.SessionUnlocked += () => _ = OnRecoveryTriggerAsync(FullScanTrigger.SessionUnlock);

        _ = StartSyncAsync(_sync);

        // ---- 6. アプリ一覧の走査（要件「アプリランチャー」）----
        // 起動のたびに AppFolder を走査してテーブルを更新する。実測で 2.7 秒かかるので
        // 起動を待たせず投げっぱなしにする。失敗しても前回の内容が残る。
        _ = ScanAppsAtStartupAsync();
    }

    /// <summary>
    /// 起動時のアプリ一覧の走査（要件「アプリランチャー」）。
    /// </summary>
    /// <remarks>
    /// 失敗しても常駐は続ける。前回の一覧はそのまま使える。
    /// 失敗の通知はランチャーを開いたときに画面内へ出す。トレイ通知にはしない。
    /// </remarks>
    private async Task ScanAppsAtStartupAsync()
    {
        if (_mainWindow is null)
        {
            return;
        }

        var logger = _services?.GetService<ILogger<App>>();

        try
        {
            var succeeded = await _mainWindow.ViewModel.ScanAppsAsync();
            logger?.LogInformation("起動時のアプリ一覧の走査が終わりました。succeeded={Succeeded}", succeeded);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "起動時のアプリ一覧の走査に失敗しました。");
        }
    }

    /// <summary>
    /// 全件走査と監視を開始する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **投げっぱなしにしない。** 以前は <c>_ = sync.StartAsync()</c> としていたため、
    /// 起動時の全件走査が例外で終わると**監視が黙って始まらず**、その事実がどこにも残らなかった。
    /// 常駐しているのに Recent フォルダの変更が反映されない、という形で表に出る。
    /// </para>
    /// <para>
    /// 走査に失敗しても常駐は続ける。既存のレコードは検索できる。
    /// </para>
    /// </remarks>
    private async Task StartSyncAsync(SyncCoordinator sync)
    {
        var logger = _services?.GetService<ILogger<App>>();

        try
        {
            await sync.StartAsync();

            // 監視の成否をログに残す。ここが分からないと「常駐しているのに更新されない」を
            // 切り分けられない。
            logger?.LogInformation(
                "同期を開始しました。watching={Watching} readOnly={ReadOnly}",
                sync.IsWatching,
                sync.IsReadOnly);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "同期を開始できませんでした。Recent フォルダの変更は反映されません。");
        }
    }

    /// <summary>
    /// スリープ復帰・ロック解除での全件走査。
    /// </summary>
    /// <remarks>
    /// **メッセージスレッドから呼ばれる。**走査そのものは <c>SyncCoordinator</c> の
    /// 直列キューへ載るため、ここで待ってもメッセージループは止めない。
    /// クールダウン内なら走査は見送られ、<c>false</c> が返る。
    /// </remarks>
    private async Task OnRecoveryTriggerAsync(FullScanTrigger trigger)
    {
        if (_sync is null)
        {
            return;
        }

        var logger = _services?.GetService<ILogger<App>>();

        try
        {
            var executed = await _sync.RequestFullScanAsync(trigger);
            logger?.LogInformation("復帰の契機を受けました（{Trigger}）。全件走査={Executed}", trigger, executed);
        }
        catch (Exception ex)
        {
            // 復帰の通知で常駐を落とさない。
            logger?.LogWarning(ex, "復帰後の全件走査に失敗しました（{Trigger}）。", trigger);
        }
    }

    private async Task ShowFirstRunPromptAsync(Core.Settings.Settings settings)
    {
        if (_services is null || _mainWindow is null)
        {
            return;
        }

        // ウィンドウを出した直後は XamlRoot がまだ無い。読み込みを待ってから開く。
        var xamlRoot = await WaitForXamlRootAsync(_mainWindow);
        if (xamlRoot is null)
        {
            return;
        }

        // ダイアログを開いている間はメイン画面を消さない。抑止の仕組みを使い回す。
        _mainWindow.IsSettingsOpen = true;
        try
        {
            var updated = await FirstRunPrompt.ShowAsync(
                xamlRoot,
                settings,
                _services.GetRequiredService<Platform.Windows.Startup.LoginStartupRegistration>(),
                _services.GetRequiredService<SettingsService>());

            _services.GetRequiredService<SettingsState>().Current = updated;
            _mainWindow.ViewModel.ApplySettings(updated);
        }
        finally
        {
            _mainWindow.IsSettingsOpen = false;
        }
    }

    /// <summary>
    /// <c>XamlRoot</c> が使えるようになるまで待つ。
    /// </summary>
    /// <remarks>
    /// <c>ContentDialog</c> は <c>XamlRoot</c> が無いと開けない。ウィンドウを表示した直後は
    /// まだ設定されていないため、内容の読み込みを待つ必要がある。
    /// </remarks>
    private static async Task<Microsoft.UI.Xaml.XamlRoot?> WaitForXamlRootAsync(Window window)
    {
        if (window.Content?.XamlRoot is { } ready)
        {
            return ready;
        }

        if (window.Content is not FrameworkElement element)
        {
            return null;
        }

        var loaded = new TaskCompletionSource<Microsoft.UI.Xaml.XamlRoot?>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            element.Loaded -= OnLoaded;
            loaded.TrySetResult(element.XamlRoot);
        }

        element.Loaded += OnLoaded;

        // 読み込みが既に終わっていてイベントが来ない場合の保険。
        var completed = await Task.WhenAny(loaded.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        element.Loaded -= OnLoaded;

        return completed == loaded.Task ? await loaded.Task : element.XamlRoot;
    }

    /// <summary>DB を開いた結果を記録し、必要ならトレイ通知で伝える。</summary>
    private void NotifyDatabaseState(DatabaseOpenResult database, ILogger logger)
    {
        switch (database.Outcome)
        {
            case DatabaseOpenOutcome.RecreatedAfterCorruption:
                // 破損検知・退避・再作成は Error 水準で残す。
                logger.LogError(
                    database.Error,
                    "データベースが破損していたため作り直しました。退避先: {Path}",
                    database.QuarantinedPath);
                _tray?.Notify("Spellbook", Messages.DatabaseRecreated);
                break;

            case DatabaseOpenOutcome.ReadOnly:
                logger.LogWarning("スキーマ版が新しいため読み取り専用で動作します。");
                _tray?.Notify("Spellbook", Messages.ReadOnlyMode, isWarning: true);
                break;

            case DatabaseOpenOutcome.Failed:
                logger.LogError(database.Error, "データベースを開けませんでした。検索機能を無効化します。");
                _tray?.Notify("Spellbook", Messages.DatabaseUnavailable(AppServices.LogDirectory), isWarning: true);
                break;
        }
    }

    /// <summary>起動引数に <c>--background</c> があるか。</summary>
    private static bool IsBackgroundStart() =>
        Environment.GetCommandLineArgs()
            .Skip(1)
            .Any(a => string.Equals(a, BackgroundArgument, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// メイン画面を表示する。
    /// </summary>
    /// <remarks>
    /// **前面化は表示の完了を待ってから行う。** 一覧を用意してから出すので、
    /// 待たずに <c>Activate</c> を呼ぶと、まだ出ていないウィンドウを前面化しようとして空振りする。
    /// </remarks>
    private async Task ShowMainWindowAsync()
    {
        if (_mainWindow is null)
        {
            return;
        }

        await _mainWindow.ShowAndFocusAsync();

        // 前面化は契機ごとに手順が違う。ここはユーザー入力起点なので直接呼ぶ。
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(_mainWindow);
        _services?.GetRequiredService<ForegroundActivator>().Activate(handle);
    }

    private void OnTrayCommand(TrayMenuCommand command)
    {
        switch (command)
        {
            case TrayMenuCommand.Show:
                Dispatch(() => _ = ShowMainWindowAsync());
                break;

            case TrayMenuCommand.Settings:
                // メイン画面を出さずに設定へ入れる。これまでは一度メイン画面を
                // 出して `/setting` と打つしかなかった。
                Dispatch(OnSettingsRequested);
                break;

            case TrayMenuCommand.Exit:
                Dispatch(() => _ = ShutdownAsync());
                break;
        }
    }

    /// <summary>
    /// アイコンの右クリックメニューから配色を変える。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **設定画面が開いていれば、そのプルダウンを動かす。**保存も当てるのも利用者が
    /// プルダウンで選んだときと同じ経路になり、画面の表示とファイルの値がずれない。
    /// </para>
    /// <para>
    /// 開いていなければ、設定画面の保存（<c>SettingsViewModel.Update</c>）と同じ順で行う:
    /// **先に現在値を進めてから保存する。**保存に失敗しても、表示と動きは選んだ値に揃える。
    /// </para>
    /// </remarks>
    private void ChangeTheme(AppTheme theme)
    {
        if (_services is null)
        {
            return;
        }

        if (_settingsWindow is not null)
        {
            _settingsWindow.SelectTheme(theme);
            return;
        }

        var state = _services.GetRequiredService<SettingsState>();
        if (state.Current.General.Theme == theme)
        {
            return;
        }

        state.Current = state.Current with { General = state.Current.General with { Theme = theme } };
        _services.GetRequiredService<SettingsService>().Save(state.Current);

        ApplyThemeToOpenWindows(theme);
    }

    /// <summary>
    /// いまの配色。
    /// </summary>
    /// <remarks>
    /// **<c>SettingsState</c> を見る。**設定画面が保存した値はここへ入るので、
    /// 後から開くウィンドウも同じ値を当てられる。設定を読めない間は OS 追従に落とす。
    /// </remarks>
    private AppTheme CurrentTheme =>
        _services?.GetService<SettingsState>()?.Current.General.Theme ?? AppTheme.System;

    /// <summary>
    /// 開いているウィンドウすべてへ配色を当てる。
    /// </summary>
    /// <remarks>
    /// **1 か所で列挙する。**ウィンドウごとに当て直すと、増やしたときに取りこぼす
    /// （<see cref="WindowChrome"/> を切り出した理由と同じ）。
    /// </remarks>
    private void ApplyThemeToOpenWindows(AppTheme theme)
    {
        ThemeApplier.Apply(_mainWindow, theme);
        ThemeApplier.Apply(_settingsWindow, theme);
        ThemeApplier.Apply(_hiddenRulesWindow, theme);
        ThemeApplier.Apply(_favoritesWindow, theme);
    }

    private SettingsWindow? _settingsWindow;

    /// <summary>
    /// 設定画面を開く。既に開いていれば前面へ出す（03。モーダルにしない）。
    /// </summary>
    private void OnSettingsRequested()
    {
        if (_services is null || _mainWindow is null)
        {
            return;
        }

        // 開いている間はメイン画面の自動非表示を抑止する。
        _mainWindow.IsSettingsOpen = true;

        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        var viewModel = new SettingsViewModel(
            _services.GetRequiredService<SettingsService>(),
            _services.GetRequiredService<Platform.Windows.Startup.LoginStartupRegistration>(),
            _services.GetRequiredService<SettingsState>(),
            _hotKey,
            _services.GetRequiredService<IRecentEntryRepository>(),
            _services.GetRequiredService<CsvImportApplier>(),
            _services.GetRequiredService<DatabaseOpenResult>().IsReadOnly);

        _settingsWindow = new SettingsWindow(viewModel);

        // 開いた時点の配色を当てる。設定画面自身がここで配色を変えることもある。
        ThemeApplier.Apply(_settingsWindow, CurrentTheme);

        // 選んだ瞬間に、開いているウィンドウすべてへ当てる。
        _settingsWindow.ThemeSelected += ApplyThemeToOpenWindows;

        // 復元でも配色が変わる。`HotkeysChanged` は下で購読しているので、
        // グローバルホットキーの登録し直しはそちらが受ける。
        viewModel.ThemeRestored += ApplyThemeToOpenWindows;

        _settingsWindow.HotkeysChanged += hotkeys =>
        {
            _mainWindow.UpdateHotkeys(hotkeys);
            _mainWindow.ViewModel.ApplySettings(viewModel.Settings);
        };

        _settingsWindow.ManageHiddenRequested += OnManageHiddenRequested;
        _settingsWindow.ManageFavoritesRequested += OnManageFavoritesRequested;

        // アプリ一覧の更新と起動回数のリセット。走査は MainViewModel が持つ。
        _settingsWindow.ScanAppsRequested += async () =>
        {
            await _mainWindow.ViewModel.ScanAppsAsync().ConfigureAwait(true);
            await RefreshAppListSummaryAsync().ConfigureAwait(true);
        };

        _settingsWindow.ResetLaunchCountsRequested += async () =>
        {
            var repository = _services.GetRequiredService<IAppEntryRepository>();
            await repository.ResetLaunchCountsAsync().ConfigureAwait(true);
            _settingsWindow?.ShowStatus(Messages.AppLaunchCountsReset);
            await RefreshAppListSummaryAsync().ConfigureAwait(true);
        };

        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            _mainWindow.IsSettingsOpen = false;

            // 一覧ウィンドウだけが残らないようにする。親を閉じたら道連れにする。
            _hiddenRulesWindow?.Close();

            // 設定の変更を検索へ即時反映する。
            _mainWindow.ViewModel.ApplySettings(viewModel.Settings);
        };

        _settingsWindow.Activate();
        _ = RefreshHiddenCountAsync();
        _ = RefreshFavoriteCountAsync();
        _ = RefreshAppListSummaryAsync();
    }

    private HiddenRulesWindow? _hiddenRulesWindow;

    /// <summary>
    /// 非表示の指定の一覧を開く。既に開いていれば前面へ出す。
    /// </summary>
    private void OnManageHiddenRequested()
    {
        if (_services is null || _mainWindow is null)
        {
            return;
        }

        if (_hiddenRulesWindow is not null)
        {
            _hiddenRulesWindow.Activate();
            return;
        }

        var viewModel = new HiddenRulesViewModel(
            _services.GetRequiredService<IHiddenRuleRepository>(),
            _services.GetService<ILogger<HiddenRulesViewModel>>())
        {
            IsReadOnly = _services.GetRequiredService<DatabaseOpenResult>().IsReadOnly,
        };

        _hiddenRulesWindow = new HiddenRulesWindow(viewModel);

        ThemeApplier.Apply(_hiddenRulesWindow, CurrentTheme);

        _hiddenRulesWindow.Closed += (_, _) =>
        {
            _hiddenRulesWindow = null;

            // 閉じた時点でメイン画面の一覧を読み直す。
            // 開いたまま裏で結果が入れ替わると、選択位置が飛ぶ。
            _mainWindow.ViewModel.InvalidatePreload();
            _ = _mainWindow.ViewModel.SearchAsync();

            _ = RefreshHiddenCountAsync();
        };

        _hiddenRulesWindow.Activate();
    }

    private FavoritesWindow? _favoritesWindow;

    /// <summary>
    /// お気に入りの管理を開く（要件「お気に入り」）。既に開いていれば前面へ出す。
    /// </summary>
    /// <remarks>非表示の指定と同じ扱い。設定画面には埋め込まない。</remarks>
    private void OnManageFavoritesRequested()
    {
        if (_services is null || _mainWindow is null)
        {
            return;
        }

        if (_favoritesWindow is not null)
        {
            _favoritesWindow.Activate();
            return;
        }

        var viewModel = new FavoritesManagerViewModel(
            _services.GetRequiredService<IFavoriteRepository>(),
            _services.GetService<ILogger<FavoritesManagerViewModel>>())
        {
            IsReadOnly = _services.GetRequiredService<DatabaseOpenResult>().IsReadOnly,
        };

        _favoritesWindow = new FavoritesWindow(viewModel);

        ThemeApplier.Apply(_favoritesWindow, CurrentTheme);

        _favoritesWindow.Closed += (_, _) =>
        {
            _favoritesWindow = null;

            // 閉じた時点でメイン画面のお気に入りを読み直す（非表示の指定と同じ理由）。
            // 開いたまま裏で入れ替わると、選択位置が飛ぶ。
            if (_mainWindow.ViewModel.IsFavoritesOpen)
            {
                _ = _mainWindow.ViewModel.ReloadFavoritesAsync();
            }

            _ = RefreshFavoriteCountAsync();
        };

        _favoritesWindow.Activate();
    }

    /// <summary>設定画面のお気に入りの件数を取り直す。</summary>
    private async Task RefreshFavoriteCountAsync()
    {
        if (_services is null || _settingsWindow is null)
        {
            return;
        }

        try
        {
            var count = await _services.GetRequiredService<IFavoriteRepository>()
                .CountAsync().ConfigureAwait(true);

            _settingsWindow?.UpdateFavoriteCount(count);
        }
        catch (Exception ex)
        {
            // 件数が出なくても設定画面は使える。押す前の判断材料が減るだけ。
            _services.GetService<ILogger<App>>()?.LogWarning(ex, "お気に入りの件数を取得できませんでした。");
        }
    }

    /// <summary>設定画面のアプリ一覧の件数と最終更新日時を取り直す。</summary>
    private async Task RefreshAppListSummaryAsync()
    {
        if (_services is null || _settingsWindow is null)
        {
            return;
        }

        try
        {
            var repository = _services.GetRequiredService<IAppEntryRepository>();
            var count = await repository.CountAsync().ConfigureAwait(true);
            var lastSyncedAt = await repository.GetLastSyncedAtAsync().ConfigureAwait(true);

            _settingsWindow?.UpdateAppListSummary(count, lastSyncedAt);
        }
        catch (Exception ex)
        {
            _services?.GetService<ILogger<App>>()?.LogWarning(ex, "アプリ一覧の件数を取得できませんでした。");
        }
    }

    /// <summary>設定画面に出す件数を取り直す。</summary>
    private async Task RefreshHiddenCountAsync()
    {
        if (_services is null || _settingsWindow is null)
        {
            return;
        }

        try
        {
            var count = await _services.GetRequiredService<IHiddenRuleRepository>()
                .CountAsync()
                .ConfigureAwait(true);

            _settingsWindow?.UpdateHiddenCount(count);
        }
        catch (Exception ex)
        {
            _services?.GetService<ILogger<App>>()
                ?.LogWarning(ex, "非表示の指定の件数を取得できませんでした。");
        }
    }

    /// <summary>UI スレッドへ渡す。</summary>
    private void Dispatch(Action action)
    {
        var queue = _mainWindow?.DispatcherQueue;
        if (queue is null || queue.HasThreadAccess)
        {
            action();
            return;
        }

        queue.TryEnqueue(() => action());
    }

    /// <summary>
    /// 終了シーケンス。監視停止 → 書き込みキューの完了待ち → ミューテックス解放。
    /// </summary>
    private async Task ShutdownAsync()
    {
        _hotKey?.Dispose();
        _tray?.Dispose();

        if (_sync is not null)
        {
            await _sync.DisposeAsync();
        }

        if (_services?.GetService<Data.WriteQueue>() is { } writeQueue)
        {
            // 進行中の書き込みの完了を最大 5 秒待つ。
            await writeQueue.DrainAsync(TimeSpan.FromSeconds(5));
        }

        _services?.GetService<MessageWindow>()?.Dispose();
        _singleInstance?.Dispose();

        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        Exit();
    }
}
