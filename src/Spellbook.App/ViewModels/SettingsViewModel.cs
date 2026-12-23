using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Spellbook.Core.Csv;
using Spellbook.Core.Repositories;
using Spellbook.Core.Settings;
using Spellbook.Data;
using Spellbook.Platform.Windows.HotKeys;
using Spellbook.Platform.Windows.Settings;
using Spellbook.Platform.Windows.Startup;

namespace Spellbook.App.ViewModels;

/// <summary>ショートカット変更の結果。</summary>
/// <param name="Accepted">受け付けたか。</param>
/// <param name="Reason">拒否した理由。受け付けた場合は <c>null</c>。</param>
public sealed record ShortcutChangeResult(bool Accepted, string? Reason);

/// <summary>
/// 設定画面の状態。
/// </summary>
/// <remarks>
/// 変更は即時保存する。「OK / キャンセル」と「すべて既定に戻す」は設けない。
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed partial class SettingsViewModel : INotifyPropertyChanged
{
    private readonly SettingsService _settingsService;
    private readonly LoginStartupRegistration _startup;
    private readonly GlobalHotKey? _hotKey;
    private readonly IRecentEntryRepository? _repository;
    private readonly CsvImportApplier? _importApplier;

    private readonly SettingsState _state;
    private string? _statusMessage;

    public SettingsViewModel(
        SettingsService settingsService,
        LoginStartupRegistration startup,
        SettingsState state,
        GlobalHotKey? hotKey = null,
        IRecentEntryRepository? repository = null,
        CsvImportApplier? importApplier = null,
        bool isReadOnly = false)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _startup = startup ?? throw new ArgumentNullException(nameof(startup));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _hotKey = hotKey;
        _repository = repository;
        _importApplier = importApplier;
        IsReadOnly = isReadOnly;

        // レジストリを真値として扱う。外部から変更されていれば設定ファイル側を合わせる。
        SynchronizeLaunchAtLogin();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>ショートカットの変更を反映させる通知。</summary>
    public event Action<HotkeySettings>? HotkeysChanged;

    /// <summary>現在の設定。<see cref="SettingsState"/> が持つ値をそのまま見せる。</summary>
    public Settings Settings => _state.Current;

    /// <summary>設定画面の下部に出す文言。</summary>
    public string? StatusMessage
    {
        get => _statusMessage;
        private set => Set(ref _statusMessage, value);
    }

    // ---- 全般 ----

    public bool LaunchAtLogin
    {
        get => Settings.General.LaunchAtLogin;
        set
        {
            if (Settings.General.LaunchAtLogin == value)
            {
                return;
            }

            // 実体はレジストリ。書けなければ設定側も変えない。
            var applied = value ? _startup.Enable(Environment.ProcessPath ?? string.Empty) : _startup.Disable();
            if (!applied)
            {
                StatusMessage = Messages.LaunchAtLoginFailed;
                OnPropertyChanged();
                return;
            }

            Update(Settings with { General = Settings.General with { LaunchAtLogin = value } });
            StatusMessage = null;
        }
    }

    public bool FilesOnlyByDefault
    {
        get => Settings.General.FilesOnlyByDefault;
        set
        {
            if (Settings.General.FilesOnlyByDefault == value)
            {
                return;
            }

            Update(Settings with { General = Settings.General with { FilesOnlyByDefault = value } });
        }
    }

    /// <summary>ファイル名だけではなくフルパスも検索対象にする。</summary>
    public bool SearchFullPath
    {
        get => Settings.General.SearchFullPath;
        set
        {
            if (Settings.General.SearchFullPath == value)
            {
                return;
            }

            Update(Settings with { General = Settings.General with { SearchFullPath = value } });
        }
    }

    /// <summary>画面再表示時に検索キーワードをクリアしない。</summary>
    public bool KeepSearchTextOnReopen
    {
        get => Settings.General.KeepSearchTextOnReopen;
        set
        {
            if (Settings.General.KeepSearchTextOnReopen == value)
            {
                return;
            }

            Update(Settings with { General = Settings.General with { KeepSearchTextOnReopen = value } });
        }
    }

    /// <summary>
    /// 起動時と再表示で出すモード。
    /// </summary>
    /// <remarks>
    /// 保存した時点で <c>Esc</c> の戻り先（段 4）が変わる。表示中のモードは動かさない。
    /// </remarks>
    public AppMode DefaultMode
    {
        get => Settings.General.DefaultMode;
        set
        {
            if (Settings.General.DefaultMode == value)
            {
                return;
            }

            Update(Settings with { General = Settings.General with { DefaultMode = value } });
        }
    }

    /// <summary>
    /// 画面の配色。
    /// </summary>
    /// <remarks>
    /// **保存した時点で表示へ効く。**再起動を待たせる理由が無い。当てるのは
    /// <c>App</c>（開いているウィンドウを知っているのはあちら）。
    /// </remarks>
    public AppTheme Theme
    {
        get => Settings.General.Theme;
        set
        {
            if (Settings.General.Theme == value)
            {
                return;
            }

            Update(Settings with { General = Settings.General with { Theme = value } });
        }
    }

    /// <summary>再表示時の初期化タイマーを使う。</summary>
    public bool ResetTimerEnabled
    {
        get => Settings.General.ResetTimerEnabled;
        set
        {
            if (Settings.General.ResetTimerEnabled == value)
            {
                return;
            }

            Update(Settings with { General = Settings.General with { ResetTimerEnabled = value } });
        }
    }

    /// <summary>初期化までの分数（1〜5）。</summary>
    /// <remarks>範囲外は受け付けない。**画面のプルダウンで縛るが、ここでも止める。**</remarks>
    public int ResetTimerMinutes
    {
        get => Settings.General.ResetTimerMinutes;
        set
        {
            if (Settings.General.ResetTimerMinutes == value
                || value is < GeneralSettings.MinimumResetTimerMinutes
                    or > GeneralSettings.MaximumResetTimerMinutes)
            {
                return;
            }

            Update(Settings with { General = Settings.General with { ResetTimerMinutes = value } });
        }
    }

    /// <summary>Esc キーで検索キーワードをクリアする。</summary>
    public bool ClearSearchTextWithEscape
    {
        get => Settings.General.ClearSearchTextWithEscape;
        set
        {
            if (Settings.General.ClearSearchTextWithEscape == value)
            {
                return;
            }

            Update(Settings with
            {
                General = Settings.General with { ClearSearchTextWithEscape = value },
            });
        }
    }

    // ---- フォルダパネル----

    /// <summary>隠しファイルとシステムファイルも表示する。</summary>
    public bool ShowHiddenFolderItems
    {
        get => Settings.FolderPanel.ShowHiddenItems;
        set
        {
            if (Settings.FolderPanel.ShowHiddenItems == value)
            {
                return;
            }

            Update(Settings with
            {
                FolderPanel = Settings.FolderPanel with { ShowHiddenItems = value },
            });
        }
    }

    /// <summary>閉じるまで開いていた場所を覚えておく。</summary>
    public bool KeepFolderLocation
    {
        get => Settings.FolderPanel.KeepLocation;
        set
        {
            if (Settings.FolderPanel.KeepLocation == value)
            {
                return;
            }

            Update(Settings with
            {
                FolderPanel = Settings.FolderPanel with { KeepLocation = value },
            });
        }
    }

    /// <summary>
    /// お気に入りの絞り込みでタグも対象にする。
    /// </summary>
    /// <remarks>
    /// 既定はオフ。オフのときは <c>#</c> を付けた語だけがタグに当たる。
    /// **オンのときのタグ側は部分一致**（印を付けていない以上、狙って書いたとは限らない）。
    /// </remarks>
    public bool MatchTagsWithoutHash
    {
        get => Settings.Favorites.MatchTagsWithoutHash;
        set
        {
            if (Settings.Favorites.MatchTagsWithoutHash == value)
            {
                return;
            }

            Update(Settings with
            {
                Favorites = Settings.Favorites with { MatchTagsWithoutHash = value },
            });
        }
    }

    // ---- ショートカット ----

    public string GlobalHotkey => Settings.Hotkeys.Global;

    /// <summary>
    /// グローバルホットキーを変更する。
    /// </summary>
    /// <remarks>
    /// 登録に失敗したら直前の設定へ戻し、理由を表示する。
    /// </remarks>
    public ShortcutChangeResult SetGlobalHotkey(string text)
    {
        if (!HotKeyConversion.TryParseGlobal(text, out var binding))
        {
            return Reject("修飾キーを 1 つ以上含む組み合わせを指定してください。");
        }

        if (_hotKey is not null)
        {
            var result = _hotKey.TryRegister(binding);
            if (!result.Succeeded)
            {
                return Reject(result.Failure == HotKeyFailure.AlreadyInUse
                    ? Messages.HotKeyRegistrationFailed
                    : "ショートカットを登録できませんでした。");
            }
        }

        Update(Settings with { Hotkeys = Settings.Hotkeys with { Global = HotKeyConversion.Format(binding) } });
        StatusMessage = null;
        HotkeysChanged?.Invoke(Settings.Hotkeys);

        return new ShortcutChangeResult(true, null);
    }

    public void ResetGlobalHotkeyToDefault() => SetGlobalHotkey(new HotkeySettings().Global);

    /// <summary>
    /// アプリ内ショートカットを変更する。
    /// </summary>
    /// <param name="name">
    /// <see cref="HotkeySettings"/> のプロパティ名。変更できるのは 4 つだけ。
    /// </param>
    public ShortcutChangeResult SetInAppHotkey(string name, string text)
    {
        if (!HotKeyText.TryParse(text, out var gesture))
        {
            return Reject("キーの組み合わせを解釈できませんでした。");
        }

        // 予約キーを先に見る。↑ に対して「修飾キーを含めてください」より
        // 「変更できない操作に割り当てられています」の方が利用者にとって的確なため。
        if (HotKeyText.ConflictsWithReserved(gesture))
        {
            return Reject("↑ ↓ Tab Alt+F4 Alt+1〜5 は変更できない操作に割り当てられています。");
        }

        if (!HotKeyText.IsAssignableInApp(gesture))
        {
            return Reject("修飾キーを含めてください。Enter・Escape・ファンクションキーは単独で使えます。");
        }

        var updated = Apply(Settings.Hotkeys, name, HotKeyText.Format(gesture));
        if (updated is null)
        {
            return Reject("変更できない操作です。");
        }

        // 相互の重複を許さない。
        var duplicate = updated.InAppEntries()
            .Where(e => e.Name != name)
            .FirstOrDefault(e => HotKeyText.TryParse(e.Value, out var other) && other == gesture);

        if (duplicate.Name is not null)
        {
            return Reject($"「{DisplayNameOf(duplicate.Name)}」と重複しています。");
        }

        Update(Settings with { Hotkeys = updated });
        StatusMessage = null;
        HotkeysChanged?.Invoke(updated);

        return new ShortcutChangeResult(true, null);
    }

    /// <summary>操作名の表示文字列。</summary>
    public static string DisplayNameOf(string name) =>
        name switch
        {
            nameof(HotkeySettings.OpenWithDefaultApp) => "既定のアプリで開く",
            nameof(HotkeySettings.OpenParentFolder) => "親フォルダを開く",
            nameof(HotkeySettings.OpenSettings) => "設定画面を開く",
            nameof(HotkeySettings.CloseWindow) => "ウィンドウを閉じる",
            _ => name,
        };

    private static HotkeySettings? Apply(HotkeySettings hotkeys, string name, string value) =>
        name switch
        {
            nameof(HotkeySettings.OpenWithDefaultApp) => hotkeys with { OpenWithDefaultApp = value },
            nameof(HotkeySettings.OpenParentFolder) => hotkeys with { OpenParentFolder = value },
            nameof(HotkeySettings.OpenSettings) => hotkeys with { OpenSettings = value },
            nameof(HotkeySettings.CloseWindow) => hotkeys with { CloseWindow = value },
            _ => null,
        };

    private ShortcutChangeResult Reject(string reason)
    {
        StatusMessage = reason;
        return new ShortcutChangeResult(false, reason);
    }

    // ---- データ----

    /// <summary>読み取り専用モードか。インポートを無効にする。</summary>
    public bool IsReadOnly { get; }

    /// <summary>インポートできるか。読み取り専用では不可。</summary>
    public bool CanImport => !IsReadOnly && _importApplier is not null;

    /// <summary>既定のエクスポートファイル名。</summary>
    public static string DefaultExportFileName => CsvFormat.BuildDefaultFileName(DateTimeOffset.Now);

    // ---- 設定のバックアップと復元----

    /// <summary>既定のバックアップファイル名。</summary>
    /// <remarks>
    /// **日付を入れる。**同じ名前だと、前回のバックアップを黙って上書きすることになる。
    /// </remarks>
    public static string DefaultBackupFileName =>
        $"spellbook-settings-{DateTimeOffset.Now:yyyyMMdd}.json";

    /// <summary>
    /// いまの設定をファイルへ書き出す。
    /// </summary>
    /// <returns>書けたか。</returns>
    /// <remarks>
    /// **設定ファイルをコピーするのではなく、いまの値を書き出す。**保存に失敗している間も
    /// 画面の表示は進んでいる（<see cref="Update"/>）ので、コピーだと画面と中身が食い違う。
    /// </remarks>
    public bool BackupSettings(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            File.WriteAllText(path, SettingsJson.Serialize(Settings), new System.Text.UTF8Encoding(false));
            StatusMessage = Messages.SettingsBackupSucceeded(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = Messages.SettingsBackupFailed(ex.Message);
            return false;
        }
    }

    /// <summary>
    /// バックアップから設定を読み戻す。
    /// </summary>
    /// <returns>戻せたか。**読めなかった場合はいまの設定を一切変えない。**</returns>
    /// <remarks>
    /// <para>
    /// **<c>window</c> 節は引き継がない。**別の画面構成の機体で取ったバックアップを当てると、
    /// ウィンドウが画面の外へ出る。位置と大きさは環境ごとの値なので、いまの値を残す。
    /// </para>
    /// <para>
    /// <c>firstRunPromptShown</c> も引き継がない。初回ポップアップを出し直す意味が無い。
    /// </para>
    /// <para>
    /// **ホットキーの登録し直しは呼び出し側の責務。**<see cref="HotkeysChanged"/> を出すので、
    /// <c>App</c> がそれを拾う（グローバルの登録は画面が持っていない）。
    /// </para>
    /// </remarks>
    public bool RestoreSettings(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = Messages.SettingsRestoreFailed(ex.Message);
            return false;
        }

        // **JSON として読めなければ何もしない。**欠落したキーは既定値になるので、
        // 別の版で取ったバックアップも読める。
        if (!SettingsJson.TryDeserialize(text, out var parsed))
        {
            StatusMessage = Messages.SettingsRestoreRejected;
            return false;
        }

        // 環境に紐づく 2 つはいまの値を残す。
        var restored = parsed with
        {
            Window = Settings.Window,
            General = parsed.General with
            {
                FirstRunPromptShown = Settings.General.FirstRunPromptShown,
            },
        };

        Update(restored);
        SynchronizeLaunchAtLogin();

        StatusMessage = Messages.SettingsRestoreSucceeded;
        HotkeysChanged?.Invoke(Settings.Hotkeys);
        ThemeRestored?.Invoke(Settings.General.Theme);
        return true;
    }

    /// <summary>復元で配色が変わった。開いているウィンドウへ当てる側が購読する。</summary>
    public event Action<AppTheme>? ThemeRestored;

    /// <summary>
    /// DB の全レコードを CSV へ書き出す。
    /// </summary>
    /// <remarks>
    /// 一時ファイルへ書き出してから指定先へ移す。書き込み失敗時に不完全なファイルを残さない。
    /// </remarks>
    public async Task<bool> ExportAsync(string path, IProgress<long>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (_repository is null)
        {
            return false;
        }

        var temporaryPath = path + ".tmp";
        try
        {
            var written = 0L;

            await using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
            await using (var writer = new StreamWriter(stream, RecentEntryCsvExporter.Encoding))
            {
                await writer.WriteAsync(RecentEntryCsvExporter.WriteHeader()).ConfigureAwait(true);

                await foreach (var entry in _repository.EnumerateAllAsync(cancellationToken).ConfigureAwait(true))
                {
                    await writer.WriteAsync(RecentEntryCsvExporter.WriteRow(entry)).ConfigureAwait(true);

                    if (++written % 1000 == 0)
                    {
                        progress?.Report(written);
                    }
                }
            }

            File.Move(temporaryPath, path, overwrite: true);
            progress?.Report(written);

            StatusMessage = Messages.ExportSucceeded(written);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporaryPath);
            StatusMessage = Messages.ExportFailed(ex.Message);
            return false;
        }
    }

    /// <summary>
    /// CSV を読み込んで DB へ反映する。
    /// </summary>
    /// <remarks>
    /// 1 行でもエラーがあれば DB を一切変更しない。進捗は 1,000 行ごと。
    /// </remarks>
    public async Task<bool> ImportAsync(string path, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!CanImport)
        {
            StatusMessage = Messages.ReadOnlyMode;
            return false;
        }

        string text;
        try
        {
            text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"{Messages.ImportRejected}（{ex.Message}）";
            return false;
        }

        var parsed = RecentEntryCsvImporter.Parse(text, DateTimeOffset.Now);
        if (!parsed.IsValid)
        {
            StatusMessage = FormatImportErrors(parsed);
            return false;
        }

        try
        {
            var outcome = await _importApplier!.ApplyAsync(parsed, progress, cancellationToken).ConfigureAwait(true);
            StatusMessage = Messages.ImportSucceeded(outcome.Added, outcome.Updated);
            return true;
        }
        catch (Exception ex) when (ex is RepositoryException or IOException)
        {
            StatusMessage = $"{Messages.ImportRejected}（{ex.Message}）";
            return false;
        }
    }

    /// <summary>行番号と理由の一覧を添える。</summary>
    private static string FormatImportErrors(CsvImportResult parsed)
    {
        const int shown = 5;

        var lines = parsed.Errors
            .Take(shown)
            .Select(e => e.LineNumber > 0 ? $"{e.LineNumber} 行目: {e.Detail}" : e.Detail);

        var suffix = parsed.Errors.Count > shown || parsed.ErrorsTruncated
            ? $"\nほか {parsed.Errors.Count - shown} 件"
            : string.Empty;

        return $"{Messages.ImportRejected}\n{string.Join('\n', lines)}{suffix}";
    }

    /// <summary>ログフォルダを開く。</summary>
    public bool OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(AppServices.LogDirectory);
            using var process = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(AppServices.LogDirectory) { UseShellExecute = true });

            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            StatusMessage = "ログフォルダを開けませんでした。";
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // ---- 表示情報 ----

    /// <summary>設定画面の下部と「Spellbook について」に出すバージョン。版とコミットハッシュの短縮形。</summary>
    public static string VersionText
    {
        get
        {
            var assembly = typeof(SettingsViewModel).Assembly;
            var informational = assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion;
            var revision = assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
                .OfType<System.Reflection.AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "SourceRevisionId")?.Value;

            return FormatVersion(informational, revision);
        }
    }

    /// <summary>コミットハッシュの短縮形の桁数（git の既定と同じ）。</summary>
    internal const int ShortRevisionLength = 7;

    /// <summary>
    /// 版とハッシュを「0.1.8 (abc1234)」の形にする。ハッシュは InformationalVersion ではなく
    /// AssemblyMetadata で受け取る。InformationalVersion に「+ハッシュ」が
    /// 残っていても版だけを使う。
    /// </summary>
    internal static string FormatVersion(string? informational, string? revision)
    {
        var version = informational;
        var plus = version?.IndexOf('+', StringComparison.Ordinal) ?? -1;
        if (plus >= 0)
        {
            version = version![..plus];
        }

        if (string.IsNullOrWhiteSpace(version))
        {
            version = "0.0.0";
        }

        if (string.IsNullOrWhiteSpace(revision))
        {
            return version;
        }

        var shortRevision = revision.Length > ShortRevisionLength ? revision[..ShortRevisionLength] : revision;
        return $"{version} ({shortRevision})";
    }

    private void SynchronizeLaunchAtLogin()
    {
        var actual = _startup.IsEnabled();
        if (actual == Settings.General.LaunchAtLogin)
        {
            return;
        }

        // 乖離していればレジストリ側に合わせる。
        Update(Settings with { General = Settings.General with { LaunchAtLogin = actual } });
    }

    /// <summary>変更を反映し、即時保存する。</summary>
    private void Update(Settings settings)
    {
        // 先に現在値を進める。保存の成否に関わらず、画面の表示と実際の動きを食い違わせない。
        _state.Current = settings;
        _settingsService.Save(settings);

        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(LaunchAtLogin));
        OnPropertyChanged(nameof(FilesOnlyByDefault));
        OnPropertyChanged(nameof(SearchFullPath));
        OnPropertyChanged(nameof(KeepSearchTextOnReopen));
        OnPropertyChanged(nameof(ClearSearchTextWithEscape));
        OnPropertyChanged(nameof(ShowHiddenFolderItems));
        OnPropertyChanged(nameof(KeepFolderLocation));
        OnPropertyChanged(nameof(MatchTagsWithoutHash));
        OnPropertyChanged(nameof(GlobalHotkey));
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        OnPropertyChanged(propertyName);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
