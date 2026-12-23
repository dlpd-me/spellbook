using System.Runtime.Versioning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Spellbook.App.ViewModels;
using Spellbook.Core.Repositories;
using Spellbook.Data;
using Spellbook.Data.Schema;
using Spellbook.Platform.Windows;
using Spellbook.Platform.Windows.HotKeys;
using Spellbook.Platform.Windows.Icons;
using Spellbook.Platform.Windows.Logging;
using Spellbook.Platform.Windows.Settings;
using Spellbook.Platform.Windows.Shell;
using Spellbook.Platform.Windows.Sync;
using Spellbook.Platform.Windows.Tray;

namespace Spellbook.App;

/// <summary>
/// DI の構成。
/// </summary>
/// <remarks>
/// <c>IHost</c> は使わない。WinUI 3 の <c>Application</c> がライフサイクルを持つため二重管理になる。
/// <c>ServiceProvider</c> だけを構築する。
/// </remarks>
[SupportedOSPlatform("windows")]
public static class AppServices
{
    /// <summary>DB ファイル。設定と同じ <c>%LOCALAPPDATA%\Spellbook\</c> に置く。</summary>
    public const string DatabaseFileName = "recent.db";

    public static ServiceProvider Build(SettingsLoadResult settingsLoad, DatabaseOpenResult databaseOpen)
    {
        ArgumentNullException.ThrowIfNull(settingsLoad);
        ArgumentNullException.ThrowIfNull(databaseOpen);

        var services = new ServiceCollection();

        // ---- ログ----
        // 保持日数を超えた古いファイルは起動時に削除する。
        var logOptions = FileLoggerOptions.FromSettings(settingsLoad.Settings.Logging, LogDirectory);
        FileLogWriter.PruneOldFiles(LogDirectory, logOptions.RetentionDays, DateOnly.FromDateTime(DateTime.Now));

        var loggerProvider = new FileLoggerProvider(logOptions, SqliteExceptionDetails.Describe);
        services.AddSingleton(loggerProvider);
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.SetMinimumLevel(logOptions.MinimumLevel);
            builder.AddProvider(loggerProvider);
        });

        services.AddSingleton(settingsLoad);
        services.AddSingleton(databaseOpen);
        services.AddSingleton(settingsLoad.Settings);

        // 実行中の現在値。設定画面を開き直しても起動時の値へ戻らないよう、
        // 保存する側がここを更新し、作り直す側がここから読む。
        services.AddSingleton(new SettingsState(settingsLoad.Settings));

        // ---- 常駐の土台 ----
        services.AddSingleton<MessageWindow>();
        services.AddSingleton<SingleInstanceGuard>();
        services.AddSingleton<ForegroundActivator>();
        services.AddSingleton<TrayIconHost>();
        services.AddSingleton<GlobalHotKey>();
        services.AddSingleton<IconProvider>();
        services.AddSingleton(sp => new SettingsService(
            filePath: null, sp.GetRequiredService<ILogger<SettingsService>>()));

        services.AddSingleton(sp => new Platform.Windows.Startup.LoginStartupRegistration(
            keyPath: null,
            valueName: null,
            sp.GetRequiredService<ILogger<Platform.Windows.Startup.LoginStartupRegistration>>()));

        // ---- 永続化 ----
        services.AddSingleton(_ => new SqliteConnectionFactory(DatabasePath));
        services.AddSingleton<WriteQueue>();
        services.AddSingleton<IRecentEntryRepository, SqliteRecentEntryRepository>();
        services.AddSingleton(sp => (SqliteRecentEntryRepository)sp.GetRequiredService<IRecentEntryRepository>());
        services.AddSingleton<IHiddenRuleRepository, SqliteHiddenRuleRepository>();
        services.AddSingleton<IAppEntryRepository, SqliteAppEntryRepository>();
        services.AddSingleton<IFavoriteRepository, SqliteFavoriteRepository>();
        services.AddSingleton<CsvImportApplier>();

        // ---- 同期 ----
        // 手で組み立てる登録では logger を明示的に渡す。渡し忘れると NullLogger になり、
        // 「ログのみへ記録する」と決めた事象が丸ごと消える。
        services.AddSingleton(sp => new RecentFolderScanner(
            RecentFolderScanner.DefaultFolderPath,
            timeProvider: null,
            sp.GetRequiredService<ILogger<RecentFolderScanner>>()));

        services.AddSingleton(sp => new RecentFolderWatcher(
            RecentFolderScanner.DefaultFolderPath,
            timeProvider: null,
            sp.GetRequiredService<ILogger<RecentFolderWatcher>>()));

        services.AddSingleton(sp => new SyncCoordinator(
            sp.GetRequiredService<RecentFolderScanner>(),
            sp.GetRequiredService<RecentFolderWatcher>(),
            sp.GetRequiredService<IRecentEntryRepository>(),
            readOnly: databaseOpen.IsReadOnly,
            timeProvider: null,
            logger: sp.GetRequiredService<ILogger<SyncCoordinator>>()));

        // ---- シェル ----
        services.AddSingleton<ITargetExistenceProbe>(_ => new FileSystemExistenceProbe());

        // 詳細パネルを開いたときの存在確認とサイズ取得。
        services.AddSingleton<ITargetInspector>(_ => new FileSystemTargetInspector());
        services.AddSingleton<IProcessStarter, ProcessStarter>();

        // 開いた対象を Windows の「最近使った項目」へ登録する。
        // ここで渡さないと登録しない（テストは渡さず、実行した PC の履歴を汚さない）。
        services.AddSingleton<IRecentDocumentRegistrar>(sp =>
            new RecentDocumentRegistrar(sp.GetService<ILogger<RecentDocumentRegistrar>>()));

        services.AddSingleton(sp => new ShellLauncher(
            sp.GetRequiredService<ITargetExistenceProbe>(),
            sp.GetRequiredService<IProcessStarter>(),
            sp.GetService<ILogger<ShellLauncher>>(),
            sp.GetRequiredService<IRecentDocumentRegistrar>()));

        // アプリランチャー（要件「アプリランチャー」）。
        services.AddSingleton<Platform.Windows.Apps.IAppFolderScanner>(sp =>
            new Platform.Windows.Apps.ShellAppFolderScanner(
                TimeProvider.System,
                sp.GetService<ILogger<Platform.Windows.Apps.ShellAppFolderScanner>>()));
        services.AddSingleton(sp => new Platform.Windows.Apps.AppLauncher(
            sp.GetRequiredService<IProcessStarter>(),
            sp.GetService<ILogger<Platform.Windows.Apps.AppLauncher>>()));

        // フォルダパネル（要件「フォルダパネル」）。列挙は 1 階層 1 回だけ。
        services.AddSingleton<Platform.Windows.Folders.IFolderEnumerator>(sp =>
            new Platform.Windows.Folders.DirectoryFolderEnumerator(
                sp.GetService<ILogger<Platform.Windows.Folders.DirectoryFolderEnumerator>>()));

        // パスのコピー。WinRT を叩くので UI スレッドから呼ぶ。
        services.AddSingleton<ITextClipboard>(sp =>
            new WindowsTextClipboard(sp.GetService<ILogger<WindowsTextClipboard>>()));

        // ---- ViewModel ----
        services.AddSingleton(sp =>
        {
            var viewModel = new MainViewModel(
                sp.GetRequiredService<IRecentEntryRepository>(),
                sp.GetRequiredService<ShellLauncher>(),
                inspector: sp.GetRequiredService<ITargetInspector>(),
                hiddenRules: sp.GetRequiredService<IHiddenRuleRepository>(),
                appEntries: sp.GetRequiredService<IAppEntryRepository>(),
                appScanner: sp.GetRequiredService<Platform.Windows.Apps.IAppFolderScanner>(),
                appLauncher: sp.GetRequiredService<Platform.Windows.Apps.AppLauncher>(),
                folderEnumerator: sp.GetRequiredService<Platform.Windows.Folders.IFolderEnumerator>(),
                clipboard: sp.GetRequiredService<ITextClipboard>(),
                favorites: sp.GetRequiredService<IFavoriteRepository>())
            {
                IsReadOnly = databaseOpen.IsReadOnly,
            };

            // 設定はまとめて反映する（項目を増やしたときの書き忘れを防ぐ）。
            viewModel.ApplySettings(settingsLoad.Settings);

            return viewModel;
        });

        return services.BuildServiceProvider();
    }

    /// <summary><c>%LOCALAPPDATA%\Spellbook\recent.db</c>。配布フォルダには置かない。</summary>
    public static string DatabasePath =>
        System.IO.Path.Combine(SettingsService.DefaultDirectory, DatabaseFileName);

    /// <summary><c>%LOCALAPPDATA%\Spellbook\logs</c>。設定画面の「ログフォルダを開く」で使う。</summary>
    public static string LogDirectory =>
        System.IO.Path.Combine(SettingsService.DefaultDirectory, "logs");

    /// <summary>
    /// 設定と DB を開き、DI を構築する。
    /// </summary>
    public static (ServiceProvider Services, SettingsLoadResult Settings, DatabaseOpenResult Database) Start()
    {
        System.IO.Directory.CreateDirectory(SettingsService.DefaultDirectory);

        var settingsService = new SettingsService();
        var settings = settingsService.Load();

        // ファイルが存在しなければ既定値で生成する。
        // 利用者が中身を見て編集できる状態を初回起動から作る。
        if (!File.Exists(settingsService.FilePath))
        {
            settingsService.Save(settings.Settings);
        }

        var database = DatabaseInitializer.Open(
            new SqliteConnectionFactory(DatabasePath), DateTimeOffset.Now);

        return (Build(settings, database), settings, database);
    }

    /// <summary>スキーマの現在版。設定画面の表示などで使う。</summary>
    public static int SchemaVersion => SchemaDefinition.CurrentVersion;
}
