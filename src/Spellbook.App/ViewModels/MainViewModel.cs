using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Core.Domain;
using Spellbook.Core.Folders;
using Spellbook.Core.Repositories;
using Spellbook.Core.Search;
using Spellbook.Core.Settings;
using Spellbook.Core.Text;
using Spellbook.Platform.Windows.Apps;
using Spellbook.Platform.Windows.Folders;
using Spellbook.Platform.Windows.Shell;

// `FolderPath` はプロパティ名と衝突する。型であることを名前で示す。
using CoreFolderPath = Spellbook.Core.Folders.FolderPath;

namespace Spellbook.App.ViewModels;

/// <summary>
/// メイン画面の状態。
/// </summary>
/// <remarks>
/// WinUI の型に依存させない。表示状態の遷移を単体テストできるようにするため。
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class MainViewModel : INotifyPropertyChanged
{
    /// <summary>検索のデバウンス。</summary>
    public static readonly TimeSpan DebounceInterval = TimeSpan.FromMilliseconds(150);

    /// <summary>初回の取得件数。</summary>
    public const int FirstPageSize = 10;

    /// <summary>2 ページ目以降の取得件数。</summary>
    public const int NextPageSize = 20;

    /// <summary>
    /// 「開く」の抑止を強制解除するまでの上限。
    /// 存在確認のタイムアウト 3 秒 + <c>ShellExecute</c> の戻りを見込む。
    /// </summary>
    public static readonly TimeSpan OpenSuppressionTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 待機の表示を出すまでの猶予。
    /// </summary>
    /// <remarks>
    /// **ローカルのファイルは十数 ms で開く。**猶予を置かないと、開くたびにバーが一瞬光るだけの
    /// 邪魔物になり、「開いた」の合図と区別がつかない。
    /// </remarks>
    public static readonly TimeSpan OpenProgressDelay = TimeSpan.FromMilliseconds(300);

    private readonly IRecentEntryRepository _repository;
    private readonly IHiddenRuleRepository? _hiddenRules;
    private readonly IAppEntryRepository? _appEntries;
    private readonly IAppFolderScanner? _appScanner;
    private readonly AppLauncher? _appLauncher;
    private readonly IFolderEnumerator? _folderEnumerator;
    private readonly ITextClipboard? _clipboard;
    private readonly IFavoriteRepository? _favorites;
    private readonly ShellLauncher _launcher;
    private readonly ITargetInspector _inspector;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    private readonly Lock _searchGate = new();
    private CancellationTokenSource? _pendingSearch;

    /// <summary>投げっぱなしにしているデバウンス＋検索。テストから完了を待つために保持する。</summary>
    private Task _pendingWork = Task.CompletedTask;

    private SearchQuery _currentQuery = SearchQuery.Empty;
    private SearchCursor? _cursor;
    private bool _hasMore;

    /// <summary>追加読み込みの実行中。スクロール中に何度も要求が来るため 1 本に絞る。</summary>
    private bool _isLoadingMore;

    /// <summary>検索の世代。検索のたびに進める。読み込み中の追加分を捨てる判定に使う。</summary>
    private int _generation;

    private string _searchText = string.Empty;
    private int _selectedIndex = -1;
    private MainViewStatus _status = MainViewStatus.Initial;
    private string? _statusMessage;
    private string? _hint;
    private bool _isOpenInProgress;
    private bool _isOpenProgressVisible;

    /// <param name="inspector">
    /// 詳細パネルを開いたときの存在確認とサイズ取得。
    /// 省略すると実ファイルを見る実装を使う。テストは数える実装を渡す。
    /// </param>
    /// <param name="hiddenRules">
    /// 非表示の指定。省略すると詳細パネルの非表示ボタンが出ない。
    /// </param>
    public MainViewModel(
        IRecentEntryRepository repository,
        ShellLauncher launcher,
        TimeProvider? timeProvider = null,
        ILogger<MainViewModel>? logger = null,
        ITargetInspector? inspector = null,
        IHiddenRuleRepository? hiddenRules = null,
        IAppEntryRepository? appEntries = null,
        IAppFolderScanner? appScanner = null,
        AppLauncher? appLauncher = null,
        IFolderEnumerator? folderEnumerator = null,
        ITextClipboard? clipboard = null,
        IFavoriteRepository? favorites = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _hiddenRules = hiddenRules;
        _appEntries = appEntries;
        _appScanner = appScanner;
        _appLauncher = appLauncher;
        _folderEnumerator = folderEnumerator;
        _clipboard = clipboard;
        _favorites = favorites;
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<MainViewModel>.Instance;
        _inspector = inspector ?? new FileSystemTargetInspector();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>「開く」に成功したのでウィンドウを隠す。</summary>
    public event Action? HideRequested;

    /// <summary><c>/setting</c> が入力された。</summary>
    public event Action? SettingsRequested;

    /// <summary>一覧の更新を始める。表示側はここから <see cref="ResultsUpdated"/> までを 1 回の更新として扱う。</summary>
    public event Action? ResultsUpdating;

    /// <summary>
    /// 一覧の更新が終わった。引数は入れ替えだったか（<c>false</c> なら追加読み込み）。
    /// </summary>
    /// <remarks>
    /// 差分更新では 1 回の検索で複数の変更通知が出る。途中で表示を描き直すと
    /// 選択が外れた中間状態が挟まり、網掛けがちらつく。表示側は途中を無視し、
    /// ここで 1 回だけ描き直す。
    ///
    /// 入れ替えのときはスクロールも先頭へ戻す。行が残るので自動では戻らない。
    /// 追加読み込みで戻すとスクロール中に引き戻されるため、引数で区別する。
    /// </remarks>
    public event Action<bool>? ResultsUpdated;

    /// <summary>
    /// フォルダパネルを閉じて、開いた時点の選択へ戻した。
    /// </summary>
    /// <remarks>
    /// **表示側はここで選択行まで送る。**戻す前の検索で一覧は先頭へ送られている
    /// （<see cref="ResultsUpdated"/>）ので、送らないと選んだ行が画面の外に隠れ、
    /// 選択が外れたように見える。
    /// </remarks>
    public event Action? SelectionRestored;

    public ObservableCollection<SearchResultItem> Results { get; } = [];

    /// <summary>設定「既定でファイルのみを表示・検索する」。</summary>
    public bool FilesOnlyByDefault { get; set; } = true;

    /// <summary>設定「ファイル名だけではなくフルパスも検索対象にする」。</summary>
    public bool SearchFullPath { get; set; } = true;

    /// <summary>
    /// 設定「画面再表示時に検索キーワードをクリアしない」。
    /// </summary>
    /// <remarks>
    /// 先読みが用意する内容もこの設定に従う。用意するものと表示時に出るものが
    /// ずれると、設定を入れた利用者にだけちらつきが戻る。
    /// **「開く」が成功したときは、この設定が有効でも検索語を消す**（2026-08-19 変更）。
    /// </remarks>
    public bool KeepSearchTextOnReopen { get; set; }

    /// <summary>設定「Esc キーで検索キーワードをクリアする」。</summary>
    public bool ClearSearchTextWithEscape { get; set; }

    /// <summary>
    /// 次に表示したときに出す検索語。先読みと再表示の両方がこれを見る。
    /// </summary>
    /// <remarks>
    /// 「開く」が成功したときは <see cref="SearchText"/> をその場で空にしているため、
    /// 設定が有効でもここは空文字を返す（2026-08-19 変更）。判定をここへ足さないのは、
    /// 先読みと再表示が別々のタイミングで呼ぶうえ、間に別の検索が入り得るため。
    /// </remarks>
    /// <remarks>
    /// **設定だけでは決まらない**。開く操作で閉じた回、初期化タイマーが過ぎた回、
    /// キーワードが空だった回は、設定が有効でも空に戻る。判断は <see cref="PlanForShow"/> の 1 か所。
    /// </remarks>
    public string TextForNextShow =>
        PlanForShow() == ReshowPlan.Initialize ? string.Empty : SearchText;

    /// <summary>
    /// 設定の「全般」をまとめて反映する。
    /// </summary>
    /// <remarks>
    /// **1 項目ずつ代入して回らない。** 反映する場所が起動時・設定画面の変更時・閉じたときの
    /// 3 か所あり、項目を増やしたときにどこか 1 か所へ書き忘れても気づけないため、
    /// 入口を 1 つに畳む。
    /// </remarks>
    /// <summary>
    /// 設定を反映する。**呼ぶのはここだけにする。**
    /// </summary>
    /// <remarks>
    /// 反映箇所が複数あるため、節ごとに呼び分けると項目を増やしたときに書き忘れる。
    /// 節が増えてもここへ 1 行足せば全ての経路に効く。
    /// </remarks>
    public void ApplySettings(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        ApplyGeneralSettings(settings.General);
        ApplyFolderPanelSettings(settings.FolderPanel);
        ApplyFavoriteSettings(settings.Favorites);
    }

    public void ApplyGeneralSettings(GeneralSettings general)

    {
        ArgumentNullException.ThrowIfNull(general);

        FilesOnlyByDefault = general.FilesOnlyByDefault;
        SearchFullPath = general.SearchFullPath;
        KeepSearchTextOnReopen = general.KeepSearchTextOnReopen;
        ClearSearchTextWithEscape = general.ClearSearchTextWithEscape;

        // **表示中のモードはここで動かさない**。設定画面はメイン画面の上で開くので、
        // 裏の一覧が入れ替わるのが見えない。切り替わるのは次の再表示から。
        DefaultMode = general.DefaultMode;

        ResetTimerEnabled = general.ResetTimerEnabled;
        ResetTimerMinutes = general.ResetTimerMinutes;
    }

    // ---- モードと既定モード（要件「モードと既定モード」）----

    private AppMode _defaultMode = AppMode.RecentFiles;

    /// <summary>
    /// 起動直後と再表示の起点になるモード。
    /// </summary>
    /// <remarks>
    /// **<c>Esc</c> の段 4 の戻り先でもある**。設定を変えた時点で戻り先は変わるが、
    /// 表示中のモードはその場では動かさない。切り替わるのは次の再表示から。
    /// </remarks>
    public AppMode DefaultMode
    {
        get => _defaultMode;
        private set => Set(ref _defaultMode, value);
    }

    /// <summary>再表示時の初期化タイマーを使うか。</summary>
    public bool ResetTimerEnabled { get; set; }

    /// <summary>初期化タイマーの分数（1〜5）。</summary>
    public int ResetTimerMinutes { get; set; } = GeneralSettings.MinimumResetTimerMinutes;

    /// <summary>
    /// いま表示しているモード。2 つの真偽値から導く。
    /// </summary>
    /// <remarks>
    /// **真偽値を足していく形にしない。**既定モードとの比較を 1 か所で行いたいので、
    /// 「どのモードか」を 1 つの値として取り出せるようにしてある。3 つは相互に排他で、
    /// 後から入ったほうが前のを畳む（<see cref="OpenFavoritesAsync"/>）。
    /// </remarks>
    public AppMode CurrentMode =>
        IsLauncherOpen ? AppMode.Apps
        : IsFavoritesOpen ? AppMode.Favorites
        : AppMode.RecentFiles;

    /// <summary>
    /// モードを切り替える（要件「モードと既定モード」）。
    /// </summary>
    /// <remarks>
    /// **表示中のモードと同じなら入力欄を空にするだけ**（要件）。`/favorites` を打ち直したときに
    /// 一覧を読み直すと、選択が先頭へ飛ぶだけで得るものが無い。
    /// </remarks>
    public async Task SwitchToModeAsync(AppMode mode, CancellationToken cancellationToken = default)
    {
        if (mode != CurrentMode)
        {
            await EnterModeAsync(mode, cancellationToken).ConfigureAwait(true);
            return;
        }

        if (SearchText.Length == 0)
        {
            return;
        }

        SearchText = string.Empty;
        await SearchAsync(string.Empty, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>
    /// 次のモードへ送る（入力欄の左のアイコンを押したとき）。
    /// </summary>
    /// <returns>送ったか。フォルダパネルを出している間は送らず <c>false</c>。</returns>
    /// <remarks>
    /// <para>
    /// 順番は <c>Recent Files → アプリ → お気に入り → Recent Files</c>。
    /// **アイコンが示している順**と同じで、一巡すると元へ戻る。
    /// </para>
    /// <para>
    /// **フォルダパネルを出しているあいだは効かせない。**あれは 3 つのモードと同列ではなく、
    /// どれかのモードの上に重ねて出す寄り道で、閉じたときに戻る先を覚えている。
    /// ここで下のモードを差し替えると、閉じた先が押す前と変わる。
    /// </para>
    /// <para>
    /// **入力欄は空になる。**送った先で絞り込みの当て先が変わるので、前の検索語を
    /// 持ち込むと結果が説明できない（`/app` や `/favorites` と揃う）。
    /// </para>
    /// </remarks>
    public async Task<bool> CycleModeAsync(CancellationToken cancellationToken = default)
    {
        if (IsFolderPanelOpen)
        {
            return false;
        }

        var next = CurrentMode switch
        {
            AppMode.RecentFiles => AppMode.Apps,
            AppMode.Apps => AppMode.Favorites,
            _ => AppMode.RecentFiles,
        };

        await EnterModeAsync(next, cancellationToken).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// そのモードを表示している状態にする。**すでにそうなら何もしない。**
    /// </summary>
    /// <remarks>
    /// <see cref="SwitchToModeAsync"/> と分けてあるのは、**入力欄の扱いが逆**だから。
    /// コマンドで同じモードを指したときは入力欄を空にする（要件）が、再表示や `Esc` で
    /// 起点へ戻すときに空にしてはいけない。設定「再表示時に検索キーワードをクリアしない」
    /// が効かなくなる。
    /// </remarks>
    private async Task EnterModeAsync(AppMode mode, CancellationToken cancellationToken)
    {
        if (mode == CurrentMode)
        {
            return;
        }

        switch (mode)
        {
            case AppMode.Apps:
                await OpenLauncherAsync(cancellationToken).ConfigureAwait(true);
                break;

            case AppMode.Favorites:
                await OpenFavoritesAsync(cancellationToken).ConfigureAwait(true);
                break;

            default:
                // Recent Files へ入る（`/recent`）。どちらも一覧を Recent Files の
                // 内容へ戻す検索を _pendingWork へ載せる。立っていなければ何もしない。
                //
                // **片方が畳めたら止める、という書き方にしない。**2 つが同時に立たないのは
                // 開く側が互いを畳んでいるからで、そこが崩れると畳み忘れがモードの
                // 取り違えとして出る（実際に踏んだ）。両方に聞けば、崩れても正しく戻る。
                CloseLauncher();
                CloseFavorites();
                break;
        }
    }

    /// <summary>
    /// <see cref="ParseOutcome"/> の切り替えを <see cref="AppMode"/> へ写す。
    /// </summary>
    /// <remarks>切り替え以外の値では呼ばない。</remarks>
    private static AppMode ToMode(ParseOutcome outcome) =>
        outcome switch
        {
            ParseOutcome.OpenLauncher => AppMode.Apps,
            ParseOutcome.OpenFavorites => AppMode.Favorites,
            _ => AppMode.RecentFiles,
        };

    /// <summary>読み取り専用モードか。表示に使う。</summary>
    public bool IsReadOnly { get; set; }

    public string SearchText
    {
        get => _searchText;
        private set => Set(ref _searchText, value);
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set => Set(ref _selectedIndex, value);
    }

    public MainViewStatus Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    /// <summary>状態表示の文字列。無ければ <c>null</c>。</summary>
    public string? StatusMessage
    {
        get => _statusMessage;
        private set => Set(ref _statusMessage, value);
    }

    /// <summary>ヒント領域の文字列。構文エラー時のみ。</summary>
    public string? Hint
    {
        get => _hint;
        private set => Set(ref _hint, value);
    }

    /// <summary>
    /// 「開く」処理の実行中。<c>true</c> の間はフォーカス喪失による非表示を抑止する。
    /// </summary>
    public bool IsOpenInProgress
    {
        get => _isOpenInProgress;
        private set => Set(ref _isOpenInProgress, value);
    }

    /// <summary>
    /// 待機の表示（不定形のバー）を出すか。
    /// </summary>
    /// <remarks>
    /// <see cref="IsOpenInProgress"/> とは別に持つ。**あちらは押した瞬間に立つ**
    /// （フォーカス喪失の抑止と連打の無視に要る）が、画面へ出すのは
    /// <see cref="OpenProgressDelay"/> を過ぎてからにする。
    /// </remarks>
    public bool IsOpenProgressVisible
    {
        get => _isOpenProgressVisible;
        private set => Set(ref _isOpenProgressVisible, value);
    }

    /// <summary>選択があり「開く」を実行できるか。0 件のときは無効。</summary>
    public bool CanOpenSelected => Results.Count > 0 && SelectedIndex >= 0 && SelectedIndex < Results.Count;

    public SearchResultItem? SelectedItem =>
        CanOpenSelected ? Results[SelectedIndex] : null;

    /// <summary>追加読み込みできるか。</summary>
    public bool HasMore => _hasMore;

    // ---- 検索----

    /// <summary>
    /// 入力が変わった。デバウンスしてから検索する。
    /// </summary>
    /// <param name="text">入力文字列。</param>
    /// <param name="isImeComposing">
    /// IME の変換中か。変換中は検索しない。確定時に改めて呼ばれる。
    /// </param>
    /// <remarks>
    /// **変換中は、張ってあったデバウンスも取り消す。**変換の直前に打った文字で張った
    /// デバウンスが変換中に満期を迎えると、変換中に検索が走って一覧が更新される。
    /// 一覧の更新は変換を確定させる（利用者からの報告）ので、変換中は何も走らせない。
    /// </remarks>
    public void OnSearchTextChanged(string text, bool isImeComposing = false)
    {
        SearchText = text ?? string.Empty;

        CancellationToken token;
        lock (_searchGate)
        {
            // 直前の検索を取り消す。
            _pendingSearch?.Cancel();
            _pendingSearch?.Dispose();

            if (isImeComposing)
            {
                _pendingSearch = null;
                return;
            }

            _pendingSearch = new CancellationTokenSource();
            token = _pendingSearch.Token;
        }

        _pendingWork = DebounceThenSearchAsync(SearchText, token);
    }

    /// <summary>
    /// テスト用。直前の入力に対するデバウンスと検索の完了を待つ。
    /// </summary>
    /// <remarks>
    /// 実時間で「デバウンスが過ぎたはず」と待つと、テストプロジェクトの並行実行で CPU を
    /// 奪われたときに判定が変わる。経過は注入した時計で作り、
    /// 完了はここで待ち合わせる。取り消された場合も
    /// <see cref="DebounceThenSearchAsync"/> が握り潰すため、待って例外にはならない。
    /// </remarks>
    internal Task PendingWorkForTesting => _pendingWork;

    private async Task DebounceThenSearchAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(DebounceInterval, _timeProvider, cancellationToken).ConfigureAwait(true);
            await SearchAsync(text, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // より新しい入力に置き換わった。
        }
    }

    /// <summary>デバウンスを挟まずに検索する。</summary>
    public Task SearchAsync(CancellationToken cancellationToken = default) =>
        SearchAsync(SearchText, cancellationToken);

    /// <summary>
    /// 一覧が「次に表示したときの内容」と一致しているか。
    /// </summary>
    /// <remarks>
    /// <c>true</c> の間は、表示時に検索し直す必要がない。表示してから結果が入れ替わる
    /// ちらつきは、ここが <c>false</c> のまま表示することで起きる。
    /// </remarks>
    public bool IsPreloaded { get; private set; }

    /// <summary>
    /// 先読みを無効にする。DB が変わったときに呼ぶ。
    /// </summary>
    public void InvalidatePreload() => IsPreloaded = false;

    // ---- 再表示の段（要件「モードと既定モード」）----

    /// <summary>再表示のときに何をするか。</summary>
    private enum ReshowPlan
    {
        /// <summary>既定モードへ戻し、入力欄を空にする。フォルダパネルも畳む。</summary>
        Initialize,

        /// <summary>閉じたときのまま出す。モードも入力欄もフォルダパネルも触らない。</summary>
        Restore,
    }

    /// <summary>非表示にした時点の状態。起動直後は <c>null</c>。</summary>
    /// <param name="CausedByOpen">開く操作の成功で閉じたか（段 1）。</param>
    /// <param name="At">非表示にした時刻（段 2）。</param>
    /// <param name="SearchText">そのときの入力欄（段 5・6）。</param>
    /// <param name="FolderPanelOpen">フォルダパネルを出していたか（段 3・4）。</param>
    private sealed record HiddenState(
        bool CausedByOpen,
        DateTimeOffset At,
        string SearchText,
        bool FolderPanelOpen);

    private HiddenState? _hidden;

    /// <summary>次の非表示が開く操作によるものか。<see cref="NotifyHidden"/> が読んで畳む。</summary>
    private bool _hideCausedByOpen;

    /// <summary>先読みが用意した計画。表示時に計画が変わっていたら用意し直す。</summary>
    private ReshowPlan? _preparedPlan;

    /// <summary>
    /// 非表示になったことを記録する。**画面側から必ず呼ぶ。**
    /// </summary>
    /// <remarks>
    /// 呼ばないと <see cref="PlanForShow"/> が「起動直後」と同じ扱い（初期化）になる。
    /// 壊れ方としては安全側だが、設定「キーワードをクリアしない」が効かなくなる。
    /// </remarks>
    public void NotifyHidden()
    {
        _hidden = new HiddenState(
            _hideCausedByOpen,
            _timeProvider.GetUtcNow(),
            SearchText,
            IsFolderPanelOpen);

        _hideCausedByOpen = false;
        _isShown = false;
    }

    /// <summary>
    /// 再表示で何をするかを決める。**上から順に見て、最初に当たった段で決まる。**
    /// </summary>
    /// <remarks>
    /// <para>
    /// 段の順序は要件「モードと既定モード」に定義がある。ここが唯一の実装で、
    /// <see cref="PreloadAsync"/> と <see cref="PrepareForShowAsync"/> の双方がこれを見る。
    /// </para>
    /// <para>
    /// **時間で答えが変わる**（段 2）ので、先読みの時点と表示の時点で違う結果になり得る。
    /// そのため両方で呼び直し、食い違ったら用意し直す。
    /// </para>
    /// </remarks>
    private ReshowPlan PlanForShow()
    {
        // 起動直後。まだ一度も閉じていないので、初期化と同じ扱いにする。
        if (_hidden is not { } hidden)
        {
            return ReshowPlan.Initialize;
        }

        // 段 1。開けた時点でその操作は終わっている。
        if (hidden.CausedByOpen)
        {
            return ReshowPlan.Initialize;
        }

        // 段 2。しばらく放置したものは「別の用事」として扱う。
        if (ResetTimerEnabled
            && _timeProvider.GetUtcNow() - hidden.At >= TimeSpan.FromMinutes(ResetTimerMinutes))
        {
            return ReshowPlan.Initialize;
        }

        // 段 3。フォルダパネルは「場所を覚えておく」が効いていれば階層ごと戻す。
        // 段 4（設定がオフ）は、この if を素通りして下の段へ落ちる。
        if (hidden.FolderPanelOpen && KeepFolderLocation)
        {
            return ReshowPlan.Restore;
        }

        // 段 5。キーワードが残っていたときだけ持ち越す。
        // 段 6・7（設定がオフ、またはキーワードが無い）は初期化。
        return KeepSearchTextOnReopen && hidden.SearchText.Length > 0
            ? ReshowPlan.Restore
            : ReshowPlan.Initialize;
    }

    /// <summary>
    /// 非表示の間に「次に表示したときの内容」を用意しておく。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 用意するのは <see cref="TextForNextShow"/> の結果。既定では検索欄が空に戻る
    /// （<see cref="PrepareForShow"/>）ので初期表示の一覧、設定
    /// 「画面再表示時に検索キーワードをクリアしない」が有効なら直前の検索語の一覧になる。
    /// **表示時に出るものと必ず一致させる。**ずれると、再検索が返るまでの間だけ古い結果が見える。
    /// </para>
    /// <para>
    /// 非表示のときだけ呼ぶこと。表示中に一覧を入れ替えると、操作中に選択がずれる。
    /// </para>
    /// </remarks>
    public async Task PreloadAsync(CancellationToken cancellationToken = default)
    {
        var plan = PlanForShow();
        _preparedPlan = plan;

        // **戻すのは初期化するときだけ**。持ち越すと決めた回に一覧を作り直すと、
        // 出した直後に入れ替わって見える。
        if (plan == ReshowPlan.Restore)
        {
            IsPreloaded = true;
            return;
        }

        // 初期化は「既定モード・入力欄は空」。**フォルダパネルも畳む。**
        // 畳まないと、既定モードの一覧を用意しても上から覆われたままになる。
        CloseFolderPanel(forget: true);
        await EnterModeAsync(DefaultMode, cancellationToken).ConfigureAwait(true);

        var text = string.Empty;
        SearchText = text;

        await SearchAsync(text, cancellationToken).ConfigureAwait(true);

        // 検索が取り消された場合はここへ来ない。到達したときだけ「用意できた」と見なす。
        IsPreloaded = true;
    }

    private async Task SearchAsync(string text, CancellationToken cancellationToken)
    {
        // フォルダパネルを表示している間は、入力欄がこの階層の絞り込みになる（要件）。
        // **階層をまたいだ検索は行わない。**ディスクへも触れず、列挙済みの配列を絞るだけ。
        if (IsFolderPanelOpen)
        {
            FilterFolderRows(text);
            return;
        }

        // アプリランチャーとお気に入りでは、入力欄が絞り込み専用になる。
        // ワイルドカードも除外もコマンドも解釈しない。**ただしモードのコマンドだけは例外**。
        // 既定モードがこの 2 つのどちらかだと、他のモードへ入る手段が無くなる。
        if (IsLauncherOpen || IsFavoritesOpen)
        {
            if (SlashCommandParser.TryParseModeCommand(text, out var modeOutcome))
            {
                await SwitchToModeAsync(ToMode(modeOutcome), cancellationToken).ConfigureAwait(true);
                return;
            }

            if (IsLauncherOpen)
            {
                await FilterAppsAsync(text, cancellationToken).ConfigureAwait(true);
                return;
            }

            // お気に入りは**問い合わせ直さず、読み込んだ全件を絞る。**
            FilterFavorites(text);
            return;
        }

        // 一覧の内容が「初期表示のもの」から動く。先読み済みの扱いを解く。
        // 先読み自身はこの後で立て直す。
        IsPreloaded = false;

        var parsed = SlashCommandParser.Parse(text);

        switch (parsed.Outcome)
        {
            case ParseOutcome.OpenSettings:
                SettingsRequested?.Invoke();
                return;

            case ParseOutcome.OpenLauncher:
                await OpenLauncherAsync(cancellationToken).ConfigureAwait(true);
                return;

            case ParseOutcome.OpenFavorites:
                await OpenFavoritesAsync(cancellationToken).ConfigureAwait(true);
                return;

            case ParseOutcome.OpenRecent:
                // 表示中と同じモードなので、入力欄を空にするだけ。
                // Recent Files 以外から `/recent` を打った場合はこの経路へ来ない
                // （あちらの入力欄は TryParseModeCommand が先に受ける）。
                await SwitchToModeAsync(AppMode.RecentFiles, cancellationToken).ConfigureAwait(true);
                return;

            case ParseOutcome.Error:
                // 構文エラーの間は検索を実行せず、直前の結果を表示したままにする。
                Hint = Messages.SyntaxHint(parsed.Error);
                StatusMessage = null;
                Status = MainViewStatus.SyntaxError;
                return;
        }

        Hint = null;
        _currentQuery = SlashCommandParser.ApplyTermTarget(
            SlashCommandParser.ApplyFileOnlyDefault(parsed.Query!, FilesOnlyByDefault),
            SearchFullPath);

        // 検索語が変わったのでページング状態を破棄する。
        _cursor = null;

        // 実行中の追加読み込みがあれば、その結果は捨てさせる。
        var generation = ++_generation;

        Status = MainViewStatus.Searching;

        try
        {
            var items = await _repository
                .SearchAsync(_currentQuery, cursor: null, FirstPageSize, cancellationToken)
                .ConfigureAwait(true);

            cancellationToken.ThrowIfCancellationRequested();

            if (generation != _generation)
            {
                // より新しい検索に追い越された。
                return;
            }

            Apply(items, replace: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "検索に失敗しました。");
            SetDatabaseError(ex);
        }
    }

    /// <summary>
    /// 追加読み込み。一覧の末尾までスクロールしたときに呼ぶ。
    /// </summary>
    /// <remarks>
    /// 続きが無いとき、すでに読み込み中のとき、待っている間に検索が走ったときは何もしない。
    /// スクロール中は要求が連続して届くため、ここで受け止めないと同じページを二重に積む。
    /// </remarks>
    public Task LoadMoreAsync(CancellationToken cancellationToken = default)
    {
        // **読み込み中なら、その読み込みを待たせる。**フォルダパネルを閉じて選択を戻す経路
        // は、画面側の「末尾が見えたら続きを読む」と同時に走ることがある。
        // 何もせず返すと、戻す側は「もう増えない」と見て探すのをやめてしまう。
        if (_isLoadingMore)
        {
            return _loadingMore;
        }

        if (!_hasMore || _cursor is null)
        {
            return Task.CompletedTask;
        }

        _loadingMore = LoadMoreCoreAsync(cancellationToken);
        return _loadingMore;
    }

    /// <summary>実行中の追加読み込み。<see cref="LoadMoreAsync"/> が重なったときに待たせる。</summary>
    private Task _loadingMore = Task.CompletedTask;

    private async Task LoadMoreCoreAsync(CancellationToken cancellationToken)
    {
        var generation = _generation;
        _isLoadingMore = true;
        try
        {
            var items = await _repository
                .SearchAsync(_currentQuery, _cursor, NextPageSize, cancellationToken)
                .ConfigureAwait(true);

            if (generation != _generation)
            {
                // 待っている間に一覧が入れ替わった。古いページを末尾へ足さない。
                return;
            }

            Apply(items, replace: false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "追加読み込みに失敗しました。");
            SetDatabaseError(ex);
        }
        finally
        {
            _isLoadingMore = false;
        }
    }

    private void Apply(IReadOnlyList<SearchResultItem> items, bool replace)
    {
        var requested = replace ? FirstPageSize : NextPageSize;

        // 一覧と、それに連動する状態をまとめて 1 回の更新として囲う。
        ResultsUpdating?.Invoke();
        try
        {
            if (replace)
            {
                Merge(items);
            }
            else
            {
                foreach (var item in items)
                {
                    Results.Add(item);
                }
            }

            // 返ってきた件数が要求数に満たなければ、それ以上は無い。
            _hasMore = items.Count == requested;
            _cursor = Results.Count > 0
                ? new SearchCursor(Results[^1].LastUsedAt, Results[^1].TargetPathKey)
                : null;

            if (replace)
            {
                // 一覧を入れ替えたら選択を先頭へ戻す。
                // 差分更新では選択行の差し替えで表示側の選択だけが外れることがあるため、
                // 値が変わらなくても必ず通知して表示を合わせ直す。
                _selectedIndex = Results.Count > 0 ? 0 : -1;
                OnPropertyChanged(nameof(SelectedIndex));
            }

            StatusMessage = Results.Count == 0 ? Messages.NoResults : null;
            Status = Results.Count == 0 ? MainViewStatus.Empty : MainViewStatus.Results;

            OnPropertyChanged(nameof(CanOpenSelected));
            OnPropertyChanged(nameof(HasMore));
        }
        finally
        {
            ResultsUpdated?.Invoke(replace);
        }
    }

    /// <summary>
    /// 既存の行を残したまま <see cref="Results"/> の内容を <paramref name="items"/> に合わせる。
    /// </summary>
    /// <remarks>
    /// <c>Clear</c> してから足し直すと <c>Reset</c> が飛び、一覧のコンテナが全て破棄・再生成される。
    /// 打鍵のたびにこれが起きると一覧が明滅する。位置ごとに突き合わせて、
    /// **変化した行だけ**通知を出す。<see cref="SearchResultItem"/> は <c>record</c> なので
    /// 値の比較がそのまま使える。
    ///
    /// 一致する行を追跡して移動させる方式は採らない。並び順は最終使用日時の降順で安定しており、
    /// 位置ごとの差し替えで残る行が十分に多いため、複雑さに見合わない。
    /// </remarks>
    private void Merge(IReadOnlyList<SearchResultItem> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (i >= Results.Count)
            {
                Results.Add(items[i]);
            }
            else if (Results[i] != items[i])
            {
                // Replace。コンテナは破棄されず、中身だけが差し替わる。
                Results[i] = items[i];
            }
        }

        // 余った行は末尾から削る。前から削ると添字がずれる。
        for (var i = Results.Count - 1; i >= items.Count; i--)
        {
            Results.RemoveAt(i);
        }
    }

    private void SetDatabaseError(Exception exception)
    {
        // 一覧を触る経路は必ず 1 回の更新として囲う。
        ResultsUpdating?.Invoke();
        try
        {
            Results.Clear();
            SelectedIndex = -1;
            _cursor = null;
            _hasMore = false;

            Hint = null;
            StatusMessage = Messages.DatabaseUnavailable(LogFolderHint);
            Status = MainViewStatus.DatabaseError;
        }
        finally
        {
            ResultsUpdated?.Invoke(true);
        }

        _ = exception;
    }

    /// <summary>ログの場所。ログ基盤ができたら差し替える。</summary>
    public string LogFolderHint { get; set; } =
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Spellbook",
            "logs");

    /// <summary>
    /// <c>Esc</c> で検索キーワードを消す。
    /// </summary>
    /// <returns>
    /// 消した場合は <c>true</c>。設定が無効、または検索欄が空で「閉じる」へ回す場合は <c>false</c>。
    /// </returns>
    /// <remarks>
    /// 空のときは消すものが無いので閉じる側へ渡す。これにより <c>Esc</c> の連打で必ず閉じられる。
    /// </remarks>
    public bool TryClearSearchText()
    {
        if (!ClearSearchTextWithEscape || SearchText.Length == 0)
        {
            return false;
        }

        OnSearchTextChanged(string.Empty);
        return true;
    }

    // ---- 選択の移動----

    /// <summary>選択を上下へ動かす。端で止める。</summary>
    public void MoveSelection(int delta)
    {
        // 表示しているものに合わせて動かす。フォルダパネルは重ねて出しているので
        // 、開いている間はそちらが操作の対象になる。
        var count = IsFolderPanelOpen ? FolderRows.Count
            : IsLauncherOpen ? AppResults.Count
            : IsFavoritesOpen ? FavoriteResults.Count
            : Results.Count;

        if (count == 0)
        {
            SelectedIndex = -1;
            return;
        }

        var next = SelectedIndex + delta;
        SelectedIndex = Math.Clamp(next, 0, count - 1);
        OnPropertyChanged(nameof(CanOpenSelected));
    }

    // ---- 開く----

    /// <summary>
    /// 選択中の対象を開く。
    /// </summary>
    /// <returns>
    /// 開こうとした場合はその結果。**選択が無い、または既に別の「開く」が走っている場合は
    /// <c>null</c>**（何もしない）。
    /// </returns>
    /// <remarks>
    /// 実行中は <see cref="IsOpenInProgress"/> を立て、フォーカス喪失による非表示を抑止する。
    /// 成功したら抑止を解除してウィンドウを隠し、失敗したら解除したうえで隠さない。
    /// </remarks>
    public Task<OperationResult?> OpenSelectedAsync(OpenMode mode) =>
        SelectedItem is { } item
            ? RunOpenAsync(() => OpenTargetAsync(item, mode))
            : Task.FromResult<OperationResult?>(null);

    private async Task<OperationResult> OpenTargetAsync(SearchResultItem item, OpenMode mode)
    {
        {
            var result = await RunWithTimeoutAsync(
                handedOff => _launcher.Open(item.TargetPath, item.TargetKind, mode, handedOff),
                item.DisplayName).ConfigureAwait(true);

            // 存在の有無が判定できたときだけ link_state を更新する。結果は待たない。
            if (!IsReadOnly && ShellLauncher.ResolveLinkState(result) is { } state)
            {
                _ = _repository.UpdateLinkStateAsync(item.TargetPathKey, state);
            }

            if (result.Succeeded)
            {
                // 開けた時点でこの検索は終わっている。設定「画面再表示時に検索キーワードを
                // クリアしない」が有効でも、成功したときだけは消す（2026-08-19 変更）。
                // ここで消しておけば、先読みも再表示も TextForNextShow を見るだけで済む。
                SearchText = string.Empty;

                StatusMessage = null;
                Status = Results.Count == 0 ? MainViewStatus.Empty : MainViewStatus.Results;
                // 開く操作で閉じた回は、次の再表示で必ず初期化する。
                _hideCausedByOpen = true;
                HideRequested?.Invoke();
            }
            else
            {
                // 結果と選択は保持したまま、失敗理由を出す。
                StatusMessage = Messages.OpenFailure(result.Reason, item.DisplayName, result.Detail);
                Status = MainViewStatus.OpenFailed;
            }

            return result;
        }
    }

    /// <summary>
    /// 一覧の上から <paramref name="position"/> 番目（1 起点）を既定アプリで開く。
    /// </summary>
    /// <param name="position"><c>Alt+1</c>〜<c>Alt+5</c> に対応する 1〜5。</param>
    /// <returns>
    /// 開こうとした場合はその結果。位置に項目が無ければ <c>null</c>（何もしない）。
    /// </returns>
    /// <remarks>
    /// <para>
    /// 対象は**集約・並び替え後の一覧の先頭から数えた位置**で、スクロール位置とも選択位置とも関係しない。
    /// 追加読み込みで 11 件目以降が増えても、この 5 つが指す先は変わらない。
    /// </para>
    /// <para>
    /// **開く前に選択をその位置へ移す。** 失敗したときのエラー表示と、
    /// 網掛けされている行を一致させるため。
    /// </para>
    /// </remarks>
    public async Task<OperationResult?> OpenAtAsync(int position)
    {
        if (position < 1 || position > Results.Count)
        {
            // 件数が足りない位置。エラーも音も出さない。
            return null;
        }

        SelectedIndex = position - 1;
        OnPropertyChanged(nameof(CanOpenSelected));

        return await OpenSelectedAsync(OpenMode.DefaultApplication).ConfigureAwait(true);
    }

    /// <summary>
    /// 「開く」を 1 つだけ走らせる。
    /// </summary>
    /// <returns>実行した結果。**既に別の「開く」が走っていれば <c>null</c>**（何もしない）。</returns>
    /// <remarks>
    /// <para>
    /// **待機中の「開く」は無視する**。受け付けると、待たされた利用者が叩き直すたびに
    /// 同じファイルが何枚も開く。判断をここへ集めているのは、キー側で止めるとマウスの
    /// ダブルクリックが素通りするため。
    /// </para>
    /// <para>
    /// 待機の表示は猶予を過ぎてから立てる。猶予の内に終わったら一度も出ない。
    /// </para>
    /// </remarks>
    private async Task<T?> RunOpenAsync<T>(Func<Task<T>> work)
        where T : class
    {
        // **シェルの返りを待たずに閉じた「開く」が残っている間も受け付けない**。
        // 画面は閉じても、アプリはまだダイアログで利用者を待っている。ここで次を渡すと
        // 同じファイルが 2 度開かれる。
        if (IsOpenInProgress || _pendingShell is { IsCompleted: false })
        {
            return null;
        }

        IsOpenInProgress = true;

        using var reveal = new CancellationTokenSource();
        var revealing = RevealOpenProgressAsync(reveal.Token);

        try
        {
            return await work().ConfigureAwait(true);
        }
        finally
        {
            // 取り消してから待ち合わせる。**投げっぱなしにしない**（例外が誰にも観測されず、
            // テストからも完了を待てなくなる。CloseLauncher で踏んだのと同じ穴）。
            reveal.Cancel();
            await revealing.ConfigureAwait(true);

            IsOpenProgressVisible = false;
            IsOpenInProgress = false;
        }
    }

    /// <summary>猶予を過ぎたら待機の表示を立てる。</summary>
    private async Task RevealOpenProgressAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(OpenProgressDelay, _timeProvider, cancellationToken).ConfigureAwait(true);
            IsOpenProgressVisible = true;
        }
        catch (OperationCanceledException)
        {
            // 猶予の内に終わった。出さない。
        }
    }

    /// <summary>
    /// 抑止が解除されないまま残らないよう、上限を超えたら諦める。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **時間では判断しない**。シェルへ渡した後に、**開いた先のアプリが前面を
    /// 取ったら**（<see cref="NotifyDeactivatedDuringOpen"/>）、返りを待たずに成功として扱う。
    /// Excel はパスワードや「読み取り専用で開きますか」を尋ねている間 DDE に応答せず、
    /// <c>ShellExecuteEx</c> はそのダイアログが閉じるまで返らない。
    /// </para>
    /// <para>
    /// 時間で打ち切らないのは、ネットワーク上の対象ではシェルの返りに数秒かかるのが普通で、
    /// 打ち切ると**開けたかどうか分からないまま画面を閉じ、失敗を見せられなくなる**ため。
    /// 前面が動かない限りは従来どおり返りを待つ。
    /// </para>
    /// <para>
    /// 返りを待たずに成功としたら、返りは裏で待ち、失敗していたら次に画面を出したときに理由を出す。
    /// 返るまでは次の「開く」を受け付けない（<see cref="RunOpenAsync{T}"/>）。
    /// </para>
    /// </remarks>
    private async Task<OperationResult> RunWithTimeoutAsync(Func<Action, OperationResult> open, string targetName)
    {
        var launched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var foreground = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _openHandOff = (launched, foreground);

        try
        {
            var work = Task.Run(() => open(() => launched.TrySetResult()));
            var handedOff = foreground.Task;

            var limit = Task.Delay(OpenSuppressionTimeout, _timeProvider);
            var completed = await Task.WhenAny(work, handedOff, limit).ConfigureAwait(true);

            if (completed == handedOff && !work.IsCompleted)
            {
                _logger.LogInformation("開いた先のアプリが前面を取ったため、シェルの返りを待たずに開けたとみなします。");
                _pendingShell = work;
                _lateOpenObservation = ObserveLateOpenAsync(work, targetName);
                return OperationResult.Success();
            }

            if (completed == handedOff)
            {
                completed = work;
            }

            return await FinishAsync(work, completed).ConfigureAwait(true);
        }
        finally
        {
            _openHandOff = null;
        }
    }

    /// <summary>実行中の「開く」の合図。シェルへ渡したか（launched）と、前面を取られたか。</summary>
    private (TaskCompletionSource Launched, TaskCompletionSource Foreground)? _openHandOff;

    /// <summary>返りを待たずに成功とした「開く」のシェル呼び出し。</summary>
    private Task? _pendingShell;

    /// <summary>
    /// 「開く」の実行中にメイン画面が前面を失った。画面側が呼ぶ。
    /// </summary>
    /// <remarks>
    /// **シェルへ渡した後だけ数える。**存在確認の間に前面が動いたのは、利用者が他を
    /// 押しただけで、開いた先のアプリではない。
    /// </remarks>
    public void NotifyDeactivatedDuringOpen()
    {
        if (_openHandOff is { } handOff && handOff.Launched.Task.IsCompleted)
        {
            handOff.Foreground.TrySetResult();
        }
    }

    private async Task<OperationResult> FinishAsync(Task<OperationResult> work, Task completed)
    {
        if (completed != work)
        {
            _logger.LogWarning("「開く」の完了を待てなかったため、抑止を解除します。");
            return OperationResult.Failure(LaunchFailureReason.NetworkUnavailable);
        }

        return await work.ConfigureAwait(true);
    }

    /// <summary>
    /// 返りを待たずに成功とした「開く」の結末を見届ける。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **失敗していたら、次に画面を出したときに理由を出す**（利用者指示）。画面はもう
    /// 閉じているので、その場では見せられない。表示中に返ってきたら、その場で出す。
    /// </para>
    /// <para>
    /// 投げっぱなしにしない。例外が誰にも観測されないまま消える。
    /// </para>
    /// </remarks>
    private async Task ObserveLateOpenAsync(Task<OperationResult> work, string targetName)
    {
        OperationResult result;
        try
        {
            result = await work.ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "返りを待たなかった「開く」が例外で終わりました。");
            result = OperationResult.Failure(LaunchFailureReason.LaunchFailed, ex.Message);
        }

        if (result.Succeeded)
        {
            return;
        }

        _logger.LogWarning("返りを待たなかった「開く」が失敗していました: {Reason}", result.Reason);
        _lateOpenFailure = Messages.OpenFailure(result.Reason, targetName, result.Detail);

        if (_isShown)
        {
            ShowLateOpenFailure();
        }
    }

    /// <summary>返りを待たずに成功とした「開く」の見届け。テストが完了を待つのに使う。</summary>
    private Task _lateOpenObservation = Task.CompletedTask;

    /// <summary>テスト用。返りを待たずに成功とした「開く」の見届けを待つ。</summary>
    internal Task LateOpenForTesting => _lateOpenObservation;

    /// <summary>返りを待たずに閉じた「開く」の失敗。次に画面を出したときに見せる。</summary>
    private string? _lateOpenFailure;

    /// <summary>画面を出しているか。<see cref="NotifyShown"/> と <see cref="NotifyHidden"/> で立て下げする。</summary>
    private bool _isShown;

    /// <summary>
    /// 画面を出し終えた。**画面側が、一覧を用意してから呼ぶ。**
    /// </summary>
    /// <remarks>
    /// 取り置いた失敗はここで出す。先に出すと、その後の検索が
    /// <see cref="StatusMessage"/> を書き換えて消してしまう。
    /// </remarks>
    public void NotifyShown()
    {
        _isShown = true;
        ShowLateOpenFailure();
    }

    private void ShowLateOpenFailure()
    {
        if (_lateOpenFailure is not { } message)
        {
            return;
        }

        _lateOpenFailure = null;
        StatusMessage = message;
        Status = MainViewStatus.OpenFailed;
    }

    // ---- 詳細パネル----

    private TargetDetail? _detail;
    private TargetInspection? _detailInspection;
    private HiddenRule? _detailHiddenBy;

    /// <summary>詳細パネルを開いているか。</summary>
    public bool IsDetailOpen => _detail is not null;

    /// <summary>パネルが出している対象。閉じていれば <c>null</c>。</summary>
    public TargetDetail? Detail
    {
        get => _detail;
        private set
        {
            if (ReferenceEquals(_detail, value))
            {
                return;
            }

            _detail = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDetailOpen));
            OnPropertyChanged(nameof(CanHideDetail));
            OnPropertyChanged(nameof(CanUnhideDetail));
            OnPropertyChanged(nameof(DetailParentPath));
        }
    }

    /// <summary>
    /// いま出している対象が隠れている理由の指定。隠れていなければ <c>null</c>。
    /// </summary>
    /// <remarks>
    /// 複数の指定に該当する場合は、より広い <see cref="HiddenScope.Subtree"/> を選ぶ
    /// （<see cref="HiddenRuleMatcher.SelectEffective"/>）。狭いほうを解除しても隠れたままで、
    /// 押しても表示が変わらないため。
    /// </remarks>
    public HiddenRule? DetailHiddenBy
    {
        get => _detailHiddenBy;
        private set
        {
            if (ReferenceEquals(_detailHiddenBy, value))
            {
                return;
            }

            _detailHiddenBy = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDetailHidden));
            OnPropertyChanged(nameof(CanHideDetail));
            OnPropertyChanged(nameof(CanUnhideDetail));
        }
    }

    /// <summary>いま出している対象が非表示か。</summary>
    public bool IsDetailHidden => _detailHiddenBy is not null;

    /// <summary>
    /// 「親フォルダごと非表示」が指定するパス。押す前に見せる。
    /// </summary>
    /// <remarks>ルート直下の対象ではドライブ全体の指定になるため、確かめられるようにする。</remarks>
    public string? DetailParentPath =>
        _detail is null ? null : TextNormalizer.GetParentPath(_detail.Latest.TargetPath);

    /// <summary>非表示の指定を足せるか。</summary>
    /// <remarks>
    /// **隠れているものをさらに隠す操作は出さない。**押せるが意味が無く、押し間違いの元になる。
    /// </remarks>
    public bool CanHideDetail => _detail is not null && _hiddenRules is not null && !IsReadOnly && !IsDetailHidden;

    /// <summary>非表示の指定を解除できるか。</summary>
    public bool CanUnhideDetail => _detail is not null && _hiddenRules is not null && !IsReadOnly && IsDetailHidden;

    /// <summary>
    /// 開いた時点の存在確認の結果。確認が返るまでは <c>null</c>。
    /// </summary>
    /// <remarks>
    /// **パネルは確認を待たずに出す。**確認は最大 3 秒かかるため、
    /// 待ってから出すと押してから間が空き、反応が無いように見える。
    /// DB にある値を先に見せ、状態とサイズだけ後から埋める。
    /// </remarks>
    public TargetInspection? DetailInspection
    {
        get => _detailInspection;
        private set => Set(ref _detailInspection, value);
    }

    /// <summary>
    /// 選択中の対象の詳細パネルを開く（`Ctrl+→`）。
    /// </summary>
    /// <returns>開いたか。選択が無い、または DB に無ければ <c>false</c>。</returns>
    /// <remarks>
    /// <para>
    /// 結果 0 件・選択なしのときは何もしない。エラーも音も出さない。
    /// </para>
    /// <para>
    /// **開いている状態で呼ぶと、閉じずに中身だけ差し替える**。
    /// 一覧（<c>Tab</c> でフォーカスを移す）で選択を変え、押し直して次を見る流れ
    /// （<c>↓</c> → <c>Ctrl+→</c> → <c>↓</c> → <c>Ctrl+→</c>）を成り立たせるため。
    /// **いったん閉じてから開き直さない。**アニメーションを切っている環境では、
    /// 閉じた瞬間に一覧が見えてちらつく。
    /// </para>
    /// <para>
    /// 選択が変わっただけでは差し替えない。**移動のたびに存在確認が走るのを避ける**。
    /// </para>
    /// </remarks>
    public async Task<bool> OpenDetailAsync(CancellationToken cancellationToken = default)
    {
        if (SelectedItem is not { } item)
        {
            return false;
        }

        // 取得の間は前の内容を出したままにする。閉じてから開くと、その隙間に一覧が見える。
        var detail = await _repository.GetDetailAsync(item.TargetPathKey, cancellationToken).ConfigureAwait(true);
        if (detail is null)
        {
            // 検索した後に同期でレコードが消えることは無いが、取り違えて空を出さない。
            _logger.LogWarning("詳細を取得できませんでした: {Path}", item.TargetPath);
            return false;
        }

        DetailInspection = null;
        Detail = detail;

        await RefreshDetailHiddenStateAsync(detail, cancellationToken).ConfigureAwait(true);
        await InspectDetailAsync(detail, cancellationToken).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// いま出している対象が、どの指定で隠れているかを取り直す。
    /// </summary>
    /// <remarks>
    /// 当たる指定をすべて取り、理由として出す 1 件を <see cref="HiddenRuleMatcher"/> で選ぶ。
    /// 選び方を SQL へ持ち込まないのは、規則が 2 か所に分かれるのを避けるため。
    /// </remarks>
    private async Task RefreshDetailHiddenStateAsync(TargetDetail detail, CancellationToken cancellationToken)
    {
        if (_hiddenRules is null)
        {
            DetailHiddenBy = null;
            return;
        }

        var pathKey = detail.Latest.TargetPathKey;
        var matching = await _hiddenRules.FindMatchingAsync(pathKey, cancellationToken).ConfigureAwait(true);

        // 待っている間に閉じられた、または別の対象へ移った場合は捨てる。
        if (!ReferenceEquals(_detail, detail))
        {
            return;
        }

        DetailHiddenBy = HiddenRuleMatcher.SelectEffective(matching, pathKey);
    }

    /// <summary>
    /// いま出している対象を、対象パスの完全一致で非表示にする。
    /// </summary>
    /// <returns>指定を足したか。</returns>
    public Task<bool> HideDetailTargetAsync(CancellationToken cancellationToken = default)
    {
        if (_detail is not { } detail)
        {
            return Task.FromResult(false);
        }

        return AddHiddenRuleAsync(detail, detail.Latest.TargetPath, HiddenScope.Exact, cancellationToken);
    }

    /// <summary>
    /// いま出している対象の親フォルダを、配下ごと非表示にする。
    /// </summary>
    /// <returns>指定を足したか。親フォルダが無ければ <c>false</c>。</returns>
    public Task<bool> HideDetailParentAsync(CancellationToken cancellationToken = default)
    {
        if (_detail is not { } detail || DetailParentPath is not { } parent)
        {
            return Task.FromResult(false);
        }

        return AddHiddenRuleAsync(detail, parent, HiddenScope.Subtree, cancellationToken);
    }

    private async Task<bool> AddHiddenRuleAsync(
        TargetDetail detail,
        string path,
        HiddenScope scope,
        CancellationToken cancellationToken)
    {
        if (!CanHideDetail || _hiddenRules is null)
        {
            return false;
        }

        try
        {
            await _hiddenRules.AddAsync(path, scope, cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "非表示の指定を追加できませんでした: {Path}", path);
            StatusMessage = Messages.HiddenRuleAddFailure;
            return false;
        }

        await AfterHiddenRulesChangedAsync(detail, cancellationToken).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// いま出している対象を隠している指定を解除する。
    /// </summary>
    /// <returns>解除したか。</returns>
    /// <remarks>
    /// 解除するのは**理由として出している 1 件**だけ。他の指定にも該当していれば隠れたままになり、
    /// パネルの表示は「非表示」のまま変わらない（そのときは残った指定が新しい理由になる）。
    /// </remarks>
    public async Task<bool> UnhideDetailAsync(CancellationToken cancellationToken = default)
    {
        if (!CanUnhideDetail || _hiddenRules is null || _detail is not { } detail || _detailHiddenBy is not { } rule)
        {
            return false;
        }

        try
        {
            if (!await _hiddenRules.RemoveAsync(rule.Id, cancellationToken).ConfigureAwait(true))
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "非表示の指定を解除できませんでした: {Path}", rule.Path);
            StatusMessage = Messages.HiddenRuleRemoveFailure;
            return false;
        }

        await AfterHiddenRulesChangedAsync(detail, cancellationToken).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// 指定を変えた後の後始末。理由を取り直し、一覧を読み直す。
    /// </summary>
    /// <remarks>
    /// 非表示にした対象は既定の一覧から消える。読み直さないと、消えるはずの行が残ったまま
    /// 「開く」まで進めてしまう。先読みも作り直しになるため無効にする。
    /// </remarks>
    private async Task AfterHiddenRulesChangedAsync(TargetDetail detail, CancellationToken cancellationToken)
    {
        await RefreshDetailHiddenStateAsync(detail, cancellationToken).ConfigureAwait(true);

        InvalidatePreload();
        await SearchAsync(cancellationToken).ConfigureAwait(true);
    }

    /// <summary>
    /// 詳細パネルを閉じる（`Esc` / `Ctrl+←`）。
    /// </summary>
    /// <returns>閉じたか。開いていなければ <c>false</c>。</returns>
    /// <remarks>
    /// <c>Esc</c> はここから順に処理する。戻り値が <c>false</c> なら次の段
    /// （検索キーワードの消去、ウィンドウの非表示）へ渡す。
    /// </remarks>
    public bool CloseDetail()
    {
        if (_detail is null)
        {
            return false;
        }

        Detail = null;
        DetailInspection = null;
        DetailHiddenBy = null;
        return true;
    }

    /// <summary>
    /// 対象 1 件の存在とサイズを確かめ、結果を <c>link_state</c> へ反映する。
    /// </summary>
    /// <remarks>
    /// 確認するのは**この 1 件だけ**。集約元のショートカットや前後の行は見ない。
    /// 到達できなかった場合は状態を変えない。切断された共有フォルダで
    /// 一斉に <c>Missing</c> にしてしまわないため。
    /// </remarks>
    private async Task InspectDetailAsync(TargetDetail detail, CancellationToken cancellationToken)
    {
        var target = detail.Latest;

        var inspection = await Task.Run(
            () => _inspector.Inspect(target.TargetPath, target.TargetKind),
            cancellationToken).ConfigureAwait(true);

        // 待っている間に閉じられた、または別の対象へ移った場合は捨てる。
        if (!ReferenceEquals(_detail, detail))
        {
            return;
        }

        DetailInspection = inspection;

        var state = inspection.Existence switch
        {
            ExistenceResult.Exists => LinkState.Exists,
            ExistenceResult.Missing => LinkState.Missing,
            _ => (LinkState?)null,
        };

        if (state is null || IsReadOnly)
        {
            return;
        }

        // 同じ対象パスのレコードすべてへ及ぼす。結果は待たない。
        _ = _repository.UpdateLinkStateAsync(target.TargetPathKey, state.Value, CancellationToken.None);
    }
    // ---- アプリランチャー----

    private bool _isLauncherOpen;
    private AppScanStatus _appScanStatus = AppScanStatus.Idle;
    private (int Scanned, int Total) _appScanProgress;
    private bool _hasCompletedAppScan;

    /// <summary>アプリランチャーを表示しているか。</summary>
    public bool IsLauncherOpen
    {
        get => _isLauncherOpen;
        private set
        {
            if (_isLauncherOpen == value)
            {
                return;
            }

            _isLauncherOpen = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CurrentMode));
            OnPropertyChanged(nameof(CanOpenSelected));
            OnPropertyChanged(nameof(IsAppListEmpty));
        }
    }

    /// <summary>アプリランチャーの一覧。並びはリポジトリが決める（起動回数の降順）。</summary>
    public ObservableCollection<AppEntry> AppResults { get; } = [];

    /// <summary>選択中のアプリ。選択が無ければ <c>null</c>。</summary>
    public AppEntry? SelectedApp =>
        IsLauncherOpen && SelectedIndex >= 0 && SelectedIndex < AppResults.Count
            ? AppResults[SelectedIndex]
            : null;

    /// <summary>走査の状態。</summary>
    public AppScanStatus AppScanStatus
    {
        get => _appScanStatus;
        private set => Set(ref _appScanStatus, value);
    }

    /// <summary>走査の進捗（取得済み, 総数）。</summary>
    public (int Scanned, int Total) AppScanProgress
    {
        get => _appScanProgress;
        private set => Set(ref _appScanProgress, value);
    }

    /// <summary>
    /// 走査が一度でも完了しているか。
    /// </summary>
    /// <remarks>
    /// <c>false</c> かつ走査中のときだけ、空の一覧に進捗だけを出す。
    /// この状態で「アプリがありません」と出さないのは、0 件が確定していないため。
    /// </remarks>
    public bool HasCompletedAppScan
    {
        get => _hasCompletedAppScan;
        private set => Set(ref _hasCompletedAppScan, value);
    }

    /// <summary>アプリ一覧の絞り込みが 0 件か。走査中の空とは区別する。</summary>
    public bool IsAppListEmpty =>
        IsLauncherOpen && AppResults.Count == 0 && HasCompletedAppScan && AppScanStatus != AppScanStatus.Scanning;

    /// <summary>
    /// アプリランチャーへ切り替える（`//`）。
    /// </summary>
    /// <returns>切り替えたか。アプリ一覧を渡していなければ <c>false</c>。</returns>
    /// <remarks>
    /// **入力欄は空にする**。Recent Files 側の検索語を持ち込むと、
    /// 当て先（表示名だけ）が変わって結果が説明できない。
    /// </remarks>
    public async Task<bool> OpenLauncherAsync(CancellationToken cancellationToken = default)
    {
        if (_appEntries is null)
        {
            return false;
        }

        // 一覧の差し替え同士は重ならない。先に入っていたほうを畳む（OpenFavoritesAsync と対称）。
        // **こちらにだけ無かった。**Recent Files からしか入れなかったうちは表に出なかったが、
        // モードのコマンドでお気に入りから直接入れるようになると、
        // お気に入りの旗が立ったまま残り、抜けたときのモードを取り違える。
        CloseFavorites();

        IsLauncherOpen = true;
        SearchText = string.Empty;
        Hint = null;
        StatusMessage = null;
        HasCompletedAppScan = await _appEntries.GetLastSyncedAtAsync(cancellationToken).ConfigureAwait(true) is not null;

        await FilterAppsAsync(string.Empty, cancellationToken).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// アプリランチャーを抜けて Recent Files の一覧へ戻る。
    /// </summary>
    /// <returns>抜けたか。表示していなければ <c>false</c>。</returns>
    /// <remarks>
    /// 戻るときも入力欄を空にする。設定「画面再表示時に検索キーワードをクリアしない」は
    /// ウィンドウの再表示の話で、ランチャーの出入りには効かせない。
    /// </remarks>
    public bool CloseLauncher()
    {
        if (!IsLauncherOpen)
        {
            return false;
        }

        IsLauncherOpen = false;
        AppResults.Clear();
        SearchText = string.Empty;
        StatusMessage = null;
        SelectedIndex = -1;

        // 一覧を Recent Files の内容へ戻す。先読みは作り直しになる。
        //
        // **投げっぱなしにせず _pendingWork へ載せる。**載せないとテストから完了を待てず、
        // CPU が奪われたときだけ assert の後で一覧が入れ替わる（間欠失敗）。
        // 実運用でも、例外が誰にも観測されないまま消える。
        InvalidatePreload();
        _pendingWork = SearchAsync(CancellationToken.None);
        return true;
    }

    /// <summary>
    /// アプリ一覧を絞り込む。
    /// </summary>
    /// <remarks>
    /// 当て先は表示名だけ。コマンドもワイルドカードも除外も解釈しない。
    /// </remarks>
    private async Task FilterAppsAsync(string filter, CancellationToken cancellationToken)
    {
        if (_appEntries is null)
        {
            return;
        }

        try
        {
            var items = await _appEntries.SearchAsync(filter, AppPageSize, cancellationToken).ConfigureAwait(true);

            cancellationToken.ThrowIfCancellationRequested();

            AppResults.Clear();
            foreach (var item in items)
            {
                AppResults.Add(item);
            }

            SelectedIndex = AppResults.Count > 0 ? 0 : -1;
            OnPropertyChanged(nameof(IsAppListEmpty));
            OnPropertyChanged(nameof(CanOpenSelected));
            ResultsUpdated?.Invoke(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "アプリ一覧を読み込めませんでした。");
            SetDatabaseError(ex);
        }
    }

    /// <summary>アプリ一覧の取得件数。Recent Files と違い追加読み込みはしない。</summary>
    public const int AppPageSize = 200;

    /// <summary>
    /// AppFolder を走査してアプリ一覧を更新する（要件「アプリランチャー」）。
    /// </summary>
    /// <returns>走査が成功したか。</returns>
    /// <remarks>
    /// <para>
    /// **失敗したときは DB を一切触らない**。途中までの集合で突き合わせると、
    /// 生きているアプリを巻き添えに削除する。前回の内容はそのまま残る。
    /// </para>
    /// <para>
    /// 走査中も一覧は出したままにする。操作も止めない。
    /// </para>
    /// </remarks>
    public async Task<bool> ScanAppsAsync(CancellationToken cancellationToken = default)
    {
        if (_appEntries is null || _appScanner is null || IsReadOnly)
        {
            return false;
        }

        if (AppScanStatus == AppScanStatus.Scanning)
        {
            // 重ねがけしない。押し直しによる中断と再開もしない。
            return false;
        }

        AppScanStatus = AppScanStatus.Scanning;
        AppScanProgress = (0, 0);

        try
        {
            var progress = new Progress<(int Scanned, int Total)>(p => AppScanProgress = p);
            var scan = await _appScanner.ScanAsync(progress, cancellationToken).ConfigureAwait(true);

            if (!scan.Succeeded)
            {
                _logger.LogError("アプリ一覧の走査に失敗しました: {Reason}", scan.FailureReason);
                AppScanStatus = AppScanStatus.Failed;

                if (IsLauncherOpen)
                {
                    StatusMessage = Messages.AppScanFailure;
                }

                return false;
            }

            await _appEntries.ReplaceAllAsync(scan.Entries, cancellationToken).ConfigureAwait(true);

            AppScanStatus = AppScanStatus.Idle;
            HasCompletedAppScan = true;

            if (IsLauncherOpen)
            {
                await FilterAppsAsync(SearchText, cancellationToken).ConfigureAwait(true);
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            AppScanStatus = AppScanStatus.Idle;
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "アプリ一覧を更新できませんでした。");
            AppScanStatus = AppScanStatus.Failed;

            if (IsLauncherOpen)
            {
                StatusMessage = Messages.AppScanFailure;
            }

            return false;
        }
    }

    /// <summary>
    /// 選択中のアプリを起動する（`Enter`）。
    /// </summary>
    /// <returns>結果。選択が無ければ <c>null</c>。</returns>
    /// <remarks>
    /// 成功したときだけウィンドウを閉じ、起動回数を 1 つ増やす（要件）。
    /// </remarks>
    public Task<OperationResult?> LaunchSelectedAppAsync() => LaunchAppAsync(SelectedApp);

    /// <summary>
    /// 上から <paramref name="position"/> 番目（1 起点）のアプリを起動する（`Alt+1`〜`Alt+5`）。
    /// </summary>
    /// <returns>結果。その位置に項目が無ければ <c>null</c>（空振り）。</returns>
    public Task<OperationResult?> LaunchAppAtAsync(int position)
    {
        if (position < 1 || position > AppResults.Count)
        {
            return Task.FromResult<OperationResult?>(null);
        }

        // 実行前に選択を合わせる。失敗したときの網掛けと表示を一致させる。
        SelectedIndex = position - 1;
        return LaunchAppAsync(AppResults[position - 1]);
    }

    private Task<OperationResult?> LaunchAppAsync(AppEntry? entry) =>
        entry is not null && _appLauncher is not null
            ? RunOpenAsync(() => LaunchAppCoreAsync(entry, _appLauncher))
            : Task.FromResult<OperationResult?>(null);

    private async Task<OperationResult> LaunchAppCoreAsync(AppEntry entry, AppLauncher launcher)
    {
        {
            var result = await Task.Run(() => launcher.Launch(entry.ParsingName)).ConfigureAwait(true);

            if (!result.Succeeded)
            {
                StatusMessage = Messages.AppLaunchFailure(result.Detail);
                return result;
            }

            // 成功したときだけ数える。結果は待たない。
            if (!IsReadOnly && _appEntries is not null)
            {
                _ = _appEntries.IncrementLaunchCountAsync(entry.ParsingKey, CancellationToken.None);
            }

            // 開く操作で閉じた回は、次の再表示で必ず初期化する。
            _hideCausedByOpen = true;
            HideRequested?.Invoke();
            return result;
        }
    }

    /// <summary>
    /// `Esc` を 1 段だけ処理する。
    /// </summary>
    /// <returns>どの段で処理したか。</returns>
    /// <remarks>
    /// <para>
    /// 上から順に試し、該当しなければ次へ渡す。**段 2（キーワードの消去）が段 3・段 4 より
    /// 上にある。**入力を持ったまま抜けると「消したはずの語で戻ってくる」ように見える。
    /// </para>
    /// <para>
    /// 段 3（フォルダパネル）と段 4（アプリランチャー）は同時に立たない。ランチャーでは
    /// `Ctrl+←` を出さないため、そこからフォルダパネルへは入れない。
    /// </para>
    /// </remarks>
    public EscapeAction HandleEscape()
    {
        if (CloseDetail())
        {
            return EscapeAction.ClosedDetail;
        }

        if (TryClearSearchText())
        {
            return EscapeAction.ClearedSearchText;
        }

        // 明示的な「やめる」なので、覚えている場所も捨てる。
        if (CloseFolderPanel(forget: true))
        {
            return EscapeAction.ClosedFolderPanel;
        }

        // **モードを抜ける段は無い**。モードの切り替えは
        // スラッシュコマンドだけで行い、`Esc` は「開いているものを閉じる」に徹する。
        // モードは非表示のあとの再表示で既定へ戻る。
        return EscapeAction.CloseWindow;
    }

    // ---- お気に入り（要件「お気に入り」）----

    private bool _isFavoritesOpen;

    /// <summary>
    /// 読み込んだ全件。**絞り込みはこの配列の上で行う**。
    /// </summary>
    /// <remarks>
    /// 全件をメモリに載せる規模で、並びも利用者の指定なので、絞り込みのたびに
    /// 問い合わせる理由が無い。アプリ一覧（毎回問い合わせる）とはここが違う。
    /// </remarks>
    private IReadOnlyList<FavoriteEntry> _allFavorites = [];

    /// <summary>お気に入りを表示しているか。</summary>
    public bool IsFavoritesOpen
    {
        get => _isFavoritesOpen;
        private set
        {
            if (_isFavoritesOpen == value)
            {
                return;
            }

            _isFavoritesOpen = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CurrentMode));
            OnPropertyChanged(nameof(CanOpenSelected));
            OnPropertyChanged(nameof(IsFavoriteListEmpty));
            OnPropertyChanged(nameof(HasNoFavorites));
        }
    }

    /// <summary>いま画面へ出す行。並びは利用者が決めた順。</summary>
    public ObservableCollection<FavoriteEntry> FavoriteResults { get; } = [];

    /// <summary>選択中のお気に入り。選択が無ければ <c>null</c>。</summary>
    public FavoriteEntry? SelectedFavorite =>
        IsFavoritesOpen && SelectedIndex >= 0 && SelectedIndex < FavoriteResults.Count
            ? FavoriteResults[SelectedIndex]
            : null;

    /// <summary>1 件も登録が無いか。</summary>
    /// <remarks>**絞り込み 0 件と分ける**。次にする操作が違う。</remarks>
    public bool HasNoFavorites => IsFavoritesOpen && _allFavorites.Count == 0;

    /// <summary>絞り込みの結果が 0 件か。登録はある。</summary>
    public bool IsFavoriteListEmpty =>
        IsFavoritesOpen && FavoriteResults.Count == 0 && _allFavorites.Count > 0;

    /// <summary>
    /// <c>#</c> を付けない語もタグへ当てる（設定）。
    /// </summary>
    public bool MatchTagsWithoutHash { get; private set; }

    /// <summary>お気に入りの設定を反映する。</summary>
    /// <remarks>
    /// **再読み込みは要らない。**当て方が変わるだけなので、表示中なら絞り直すだけでよい。
    /// </remarks>
    public void ApplyFavoriteSettings(FavoriteSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (MatchTagsWithoutHash == settings.MatchTagsWithoutHash)
        {
            return;
        }

        MatchTagsWithoutHash = settings.MatchTagsWithoutHash;
        OnPropertyChanged(nameof(MatchTagsWithoutHash));

        if (IsFavoritesOpen)
        {
            FilterFavorites(SearchText);
        }
    }

    /// <summary>
    /// お気に入りへ切り替える（<c>/favorites</c>）。
    /// </summary>
    /// <returns>切り替えたか。お気に入りを渡していなければ <c>false</c>。</returns>
    /// <param name="keepSearchText">
    /// 入力欄をそのまま使うか。**フォルダパネルから戻るときだけ <c>true</c>**。
    /// </param>
    /// <remarks>
    /// **入力欄は空にする**。当て先が変わるので、
    /// 前の検索語を持ち込むと結果が説明できない。
    /// </remarks>
    public async Task<bool> OpenFavoritesAsync(
        CancellationToken cancellationToken = default, bool keepSearchText = false)
    {
        if (_favorites is null)
        {
            return false;
        }

        // 一覧の差し替え同士は重ならない。先に入っていたほうを畳む。
        CloseLauncher();

        IsFavoritesOpen = true;

        if (!keepSearchText)
        {
            SearchText = string.Empty;
        }

        Hint = null;
        StatusMessage = null;

        await ReloadFavoritesAsync(cancellationToken).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// お気に入りを抜けて Recent Files の一覧へ戻る。
    /// </summary>
    /// <returns>抜けたか。表示していなければ <c>false</c>。</returns>
    public bool CloseFavorites()
    {
        if (!IsFavoritesOpen)
        {
            return false;
        }

        IsFavoritesOpen = false;
        FavoriteResults.Clear();
        _allFavorites = [];
        SearchText = string.Empty;
        StatusMessage = null;
        SelectedIndex = -1;

        // CloseLauncher と同じ理由で _pendingWork へ載せる（投げっぱなしにしない）。
        InvalidatePreload();
        _pendingWork = SearchAsync(CancellationToken.None);
        return true;
    }

    /// <summary>DB から読み直して絞り込みを当て直す。</summary>
    public async Task ReloadFavoritesAsync(CancellationToken cancellationToken = default)
    {
        if (_favorites is null)
        {
            return;
        }

        try
        {
            _allFavorites = await _favorites.ListAsync(cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();

            FilterFavorites(SearchText);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "お気に入りを読み込めませんでした。");
            SetDatabaseError(ex);
        }
    }

    /// <summary>
    /// 読み込んだ全件を絞る。
    /// </summary>
    /// <remarks>**問い合わせ直さない。**並びは利用者の指定なので、絞っても順序は変わらない。</remarks>
    private void FilterFavorites(string filter)
    {
        var parsed = FavoriteFilter.Parse(filter);

        FavoriteResults.Clear();
        foreach (var entry in _allFavorites)
        {
            if (parsed.Matches(entry, MatchTagsWithoutHash))
            {
                FavoriteResults.Add(entry);
            }
        }

        SelectedIndex = FavoriteResults.Count > 0 ? 0 : -1;
        OnPropertyChanged(nameof(HasNoFavorites));
        OnPropertyChanged(nameof(IsFavoriteListEmpty));
        OnPropertyChanged(nameof(CanOpenSelected));
        ResultsUpdated?.Invoke(true);
    }

    /// <summary>選択中のお気に入りを開く（<c>Enter</c> / <c>Ctrl+Enter</c>）。</summary>
    /// <returns>結果。選択が無ければ <c>null</c>。</returns>
    public Task<OperationResult?> OpenSelectedFavoriteAsync(OpenMode mode) =>
        OpenFavoriteAsync(SelectedFavorite, mode);

    /// <summary>上から <paramref name="position"/> 番目（1 起点）を開く（<c>Alt+1</c>〜<c>Alt+5</c>）。</summary>
    public Task<OperationResult?> OpenFavoriteAtAsync(int position)
    {
        if (position < 1 || position > FavoriteResults.Count)
        {
            return Task.FromResult<OperationResult?>(null);
        }

        // 実行前に選択を合わせる。失敗したときの網掛けと表示を一致させる。
        SelectedIndex = position - 1;
        return OpenFavoriteAsync(FavoriteResults[position - 1], OpenMode.DefaultApplication);
    }

    private Task<OperationResult?> OpenFavoriteAsync(FavoriteEntry? entry, OpenMode mode) =>
        entry is null ? Task.FromResult<OperationResult?>(null)
            : RunOpenAsync(() => OpenFavoriteCoreAsync(entry, mode));

    /// <summary>
    /// お気に入りを開き、**結果を <c>is_missing</c> へ書き戻す**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **存在確認をするのはここだけ。**一覧の表示では判定しない（要件の禁止事項）。
    /// <c>ShellLauncher</c> が元々 1 件の確認をするので、その結果を使うだけで済む。
    /// </para>
    /// <para>
    /// 書き戻すのは <see cref="OpenMode.DefaultApplication"/> のときだけ。
    /// <c>Ctrl+Enter</c> は親フォルダの存在を見ており、対象そのものの結果ではない。
    /// </para>
    /// </remarks>
    private async Task<OperationResult> OpenFavoriteCoreAsync(FavoriteEntry entry, OpenMode mode)
    {
        var result = await RunWithTimeoutAsync(
            handedOff => _launcher.Open(entry.TargetPath, entry.TargetKind, mode, handedOff),
            entry.DisplayName).ConfigureAwait(true);

        if (mode == OpenMode.DefaultApplication)
        {
            await UpdateFavoriteMissingAsync(entry, result).ConfigureAwait(true);
        }

        if (result.Succeeded)
        {
            StatusMessage = null;
            // 開く操作で閉じた回は、次の再表示で必ず初期化する。
            _hideCausedByOpen = true;
            HideRequested?.Invoke();
        }
        else
        {
            StatusMessage = Messages.OpenFailure(result.Reason, entry.DisplayName, result.Detail);
            Status = MainViewStatus.OpenFailed;
        }

        return result;
    }

    /// <summary>
    /// 「見つからなかった」記録を開く操作の結果へ合わせる。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 立てるのは <c>NotFound</c> のときだけ。権限やネットワークの失敗では立てない
    /// （**対象が無いとは限らない**）。開けたら消す。
    /// </para>
    /// <para>
    /// 値が変わらないときは書き込まない。開くたびに UPDATE を投げる意味が無い。
    /// </para>
    /// </remarks>
    private async Task UpdateFavoriteMissingAsync(FavoriteEntry entry, OperationResult result)
    {
        if (_favorites is null || entry.Id == 0)
        {
            return;
        }

        var missing = result switch
        {
            { Succeeded: true } => false,
            { Reason: LaunchFailureReason.NotFound } => true,

            // それ以外は存在の有無が判定できていない。記録を動かさない。
            _ => entry.IsMissing,
        };

        if (missing == entry.IsMissing)
        {
            return;
        }

        try
        {
            await _favorites.SetMissingAsync(entry.Id, missing).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // 記録できなくても「開く」の結果は変えない。次に開いたときに書き直せる。
            _logger.LogWarning(ex, "お気に入りの状態を更新できませんでした: {Path}", entry.TargetPath);
            return;
        }

        ReplaceFavorite(entry with { IsMissing = missing });
    }

    /// <summary>読み込んだ全件と表示中の行を、書き換えた 1 件で差し替える。</summary>
    private void ReplaceFavorite(FavoriteEntry updated)
    {
        _allFavorites = [.. _allFavorites.Select(e => e.Id == updated.Id ? updated : e)];

        for (var i = 0; i < FavoriteResults.Count; i++)
        {
            if (FavoriteResults[i].Id == updated.Id)
            {
                FavoriteResults[i] = updated;
                break;
            }
        }
    }

    // ---- フォルダパネル----

    private readonly FolderHistory _folderHistory = new();

    private FolderListing? _folderListing;
    private CancellationTokenSource? _folderLoad;

    private bool _isFolderPanelOpen;
    private string _folderPath = string.Empty;
    private FolderPanelStatus _folderStatus = FolderPanelStatus.Loading;
    private int _folderLoadedCount;
    private string? _rememberedFolderPath;

    /// <summary>
    /// お気に入りから開いたか。閉じたときに戻す先を決める。
    /// </summary>
    /// <remarks>
    /// **戻す先を間違えると、寄り道から帰った先が別の一覧になる。**お気に入りで
    /// `Ctrl+←` を押して閉じたら、お気に入りへ戻るのが自然。
    /// </remarks>
    private bool _favoritesBeforeFolderPanel;

    /// <summary>パスをコピーした結果の知らせ。3 秒で消える。</summary>
    private string? _folderNotice;

    /// <summary>知らせを消す予約。次のコピーと階層の移動で取り消す。</summary>
    private CancellationTokenSource? _folderNoticeExpiry;

    /// <summary>
    /// パネルを開いたときに結果一覧で選んでいた対象。閉じたら戻す。
    /// </summary>
    /// <remarks>
    /// **位置ではなくキーで覚える。**閉じたときの検索は開いたときと同じとは限らず
    /// （その間に同期が走ることがある）、位置で戻すと別の対象が選ばれる。
    /// </remarks>
    private string? _selectionBeforeFolderPanel;

    /// <summary>
    /// パネルを開いたときに結果一覧へ読み込んであった件数。
    /// </summary>
    /// <remarks>
    /// 閉じたときの検索は最初のページしか返さない。**追加読み込みで出した行を選んでいたら、
    /// この件数までは読み直して探す。**それより先は読まない（対象が消えていたときに、
    /// 全件を読み切るまで止まらなくなる）。
    /// </remarks>
    private int _loadedCountBeforeFolderPanel;

    /// <summary>
    /// パネルを開いたときにお気に入りで選んでいた対象。閉じたら戻す。
    /// </summary>
    /// <remarks>
    /// **結果一覧とは別に持つ。**お気に入りの行はパスではなく <c>Id</c> で決まり、
    /// 同じパスを違う表示名で 2 件登録できる。
    /// </remarks>
    private long? _favoriteSelectionBeforeFolderPanel;

    /// <summary>
    /// パネルを開いたときの検索キーワード。閉じたら戻す。
    /// </summary>
    /// <remarks>
    /// 開くときに空へするのは、入力欄がこの階層の絞り込みへ変わるため（要件）。
    /// **消したのはこちらの都合なので、返すのもこちらの責任。**
    /// </remarks>
    private string _searchTextBeforeFolderPanel = string.Empty;

    /// <summary>フォルダパネルを表示しているか。</summary>
    public bool IsFolderPanelOpen
    {
        get => _isFolderPanelOpen;
        private set
        {
            if (Set(ref _isFolderPanelOpen, value))
            {
                OnPropertyChanged(nameof(CanOpenSelected));

                // ツールバーの押せる／押せないは開閉でも変わる。
                OnPropertyChanged(nameof(CanGoFolderUp));
                OnPropertyChanged(nameof(CanUseFolderPath));
            }
        }
    }

    /// <summary>いま表示している階層。</summary>
    public string FolderPath
    {
        get => _folderPath;
        private set
        {
            if (Set(ref _folderPath, value))
            {
                // ルートへ着いたら「親へ」が押せなくなる。
                OnPropertyChanged(nameof(CanGoFolderUp));
                OnPropertyChanged(nameof(CanUseFolderPath));
            }
        }
    }

    public FolderPanelStatus FolderStatus
    {
        get => _folderStatus;
        private set => Set(ref _folderStatus, value);
    }

    /// <summary>読み込み中に読めた件数。**総数ではない。**</summary>
    public int FolderLoadedCount
    {
        get => _folderLoadedCount;
        private set => Set(ref _folderLoadedCount, value);
    }

    /// <summary>
    /// いま画面へ出す行。
    /// </summary>
    /// <remarks>
    /// **中身だけが並ぶ**。「..（親フォルダへ）」の行は置かない。
    /// 親へ上がるのはツールバーと <c>Alt+↑</c> の役目。
    /// </remarks>
    public ObservableCollection<FolderEntry> FolderRows { get; } = [];

    public FolderEntry? SelectedFolderRow =>
        SelectedIndex >= 0 && SelectedIndex < FolderRows.Count ? FolderRows[SelectedIndex] : null;

    /// <summary>この階層の件数（隠し項目を除く）。上部の件数表示に使う。</summary>
    public int FolderVisibleCount => _folderListing?.VisibleCount ?? 0;

    /// <summary>追加読み込みの余地があるか。</summary>
    public bool FolderHasMore => _folderListing?.HasMore == true;

    public bool CanGoFolderBack => _folderHistory.CanGoBack;

    public bool CanGoFolderForward => _folderHistory.CanGoForward;

    /// <summary>
    /// 親フォルダへ上がれるか（ツールバーの 3 つ目）。
    /// </summary>
    /// <remarks>
    /// ルート（ドライブ直下・UNC の共有直下）にいると上がれない。**ボタンは消さずに
    /// 淡くする**ので、この値だけで足りる。
    /// </remarks>
    public bool CanGoFolderUp =>
        IsFolderPanelOpen && FolderPath.Length > 0 && CoreFolderPath.GetParent(FolderPath) is not null;

    /// <summary>
    /// いまの階層に対して操作できるか（ツールバーの 4 つ目・5 つ目）。
    /// </summary>
    public bool CanUseFolderPath => IsFolderPanelOpen && FolderPath.Length > 0;

    /// <summary>
    /// パスをコピーした結果の知らせ。
    /// </summary>
    /// <remarks>
    /// 出す場所はフッターの左で、件数と読み込み中の進捗と同じ枠を**一時的に借りる。**
    /// 出ていない間は <c>null</c>。
    /// </remarks>
    public string? FolderNotice
    {
        get => _folderNotice;
        private set => Set(ref _folderNotice, value);
    }

    /// <summary>隠し・システム属性の項目も出す（設定）。</summary>
    public bool ShowHiddenFolderItems { get; private set; }

    /// <summary><c>Esc</c> で閉じるまで開いていた階層を覚える（設定）。</summary>
    public bool KeepFolderLocation { get; private set; } = true;

    /// <summary>
    /// フォルダパネルの設定を反映する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 隠し項目の切り替えでは**再列挙しない**。属性は列挙の時点で持っている。
    /// 開いている階層があれば、その場で行と件数だけが変わる。
    /// </para>
    /// <para>
    /// 「覚えておく」をオフにしたら、**記憶している場所をその場で捨てる。**オンへ戻しても
    /// 戻らない。復元できると、切ったつもりの機能が生き返って見える。
    /// </para>
    /// </remarks>
    public void ApplyFolderPanelSettings(FolderPanelSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (ShowHiddenFolderItems != settings.ShowHiddenItems)
        {
            ShowHiddenFolderItems = settings.ShowHiddenItems;
            OnPropertyChanged(nameof(ShowHiddenFolderItems));

            if (_folderListing?.SetShowHiddenItems(settings.ShowHiddenItems) == true)
            {
                RefreshFolderRows(resetSelection: true);
            }
        }

        KeepFolderLocation = settings.KeepLocation;
        OnPropertyChanged(nameof(KeepFolderLocation));

        if (!settings.KeepLocation)
        {
            _rememberedFolderPath = null;
        }
    }

    /// <summary>
    /// フォルダパネルを開く（<c>Ctrl+←</c>）。
    /// </summary>
    /// <returns>開いたか。開く場所が決まらなければ <c>false</c>。</returns>
    /// <remarks>
    /// <para>
    /// 起点は、覚えている階層があればそこ（設定が有効なとき）、無ければ選択中の対象の場所。
    /// **選択がファイルなら親フォルダ、フォルダならそのフォルダ**（要件）。
    /// </para>
    /// <para>
    /// 呼び出し側（<c>KeyRouter</c>）が、詳細パネルとアプリランチャーの条件を先に見る。
    /// ここでは「開ける場所があるか」だけを判断する。
    /// </para>
    /// </remarks>
    public async Task<bool> OpenFolderPanelAsync(CancellationToken cancellationToken = default)
    {
        if (_folderEnumerator is null || IsFolderPanelOpen)
        {
            return false;
        }

        var remembered = KeepFolderLocation ? _rememberedFolderPath : null;
        var start = remembered ?? ResolveFolderStart();

        if (start is null)
        {
            return false;
        }

        // どのモードから開いたかを覚える。閉じたときに戻す先が変わる。
        _favoritesBeforeFolderPanel = IsFavoritesOpen;

        // **選んでいた対象を、開いた先でも選ぶ**。ファイルなら親の中に見つかる。
        // フォルダのときは自分自身の中身が出るので見つからず、先頭のままになる。
        //
        // **覚えている場所から開くときは選ばない。**そこに居るとは限らず、たまたま同じ名前が
        // あったときだけ選ばれるのは説明できない。
        var selectPath = remembered is null
            ? IsFavoritesOpen ? SelectedFavorite?.TargetPath : SelectedItem?.TargetPath
            : null;

        // 閉じたときに戻すため、いまの選択とキーワードを覚える。
        _selectionBeforeFolderPanel = SelectedItem?.TargetPathKey;
        _loadedCountBeforeFolderPanel = Results.Count;
        _favoriteSelectionBeforeFolderPanel = SelectedFavorite?.Id;
        _searchTextBeforeFolderPanel = SearchText;

        IsFolderPanelOpen = true;
        SearchText = string.Empty;
        Hint = null;
        StatusMessage = null;

        await NavigateFolderAsync(start, cancellationToken, selectPath: selectPath).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// 選択中の対象から、開く階層を決める。
    /// </summary>
    /// <remarks>
    /// **お気に入りからも開ける**。アプリランチャーと違い、
    /// お気に入りは必ず実体のパスを持つ。
    /// </remarks>
    private string? ResolveFolderStart()
    {
        var (path, kind) = IsFavoritesOpen
            ? SelectedFavorite is { } favorite ? (favorite.TargetPath, favorite.TargetKind) : (null, default)
            : SelectedItem is { } item ? (item.TargetPath, item.TargetKind) : (null, default);

        if (path is null)
        {
            return null;
        }

        // **`TextNormalizer.GetParentPath` は使わない。**末尾に区切りを残す形を返すうえ、
        // UNC では共有ルートを越えて `\\server\` を返す（CoreFolderPath の注記）。
        return kind == TargetKind.Folder
            ? CoreFolderPath.Normalize(path)
            : CoreFolderPath.GetParent(path);
    }

    /// <summary>
    /// フォルダパネルを閉じる。
    /// </summary>
    /// <returns>閉じたか。表示していなければ <c>false</c>。</returns>
    /// <remarks>
    /// **読み込み中なら中止する**。履歴は捨てる。
    /// 覚えている場所を捨てるかどうかは呼び出し側が決める。
    /// </remarks>
    public bool CloseFolderPanel(bool forget = true)
    {
        if (!IsFolderPanelOpen)
        {
            return false;
        }

        CancelFolderLoad();
        ClearFolderNotice();

        IsFolderPanelOpen = false;
        FolderRows.Clear();
        _folderListing = null;
        _folderHistory.Clear();
        FolderPath = string.Empty;
        FolderLoadedCount = 0;
        StatusMessage = null;
        SelectedIndex = -1;

        // **開いたときに消したキーワードを返す**。この後の検索がこの値を使うので、
        // 一覧も開く前の絞り込みへ戻る。
        SearchText = _searchTextBeforeFolderPanel;
        _searchTextBeforeFolderPanel = string.Empty;

        if (forget)
        {
            _rememberedFolderPath = null;
        }

        OnPropertyChanged(nameof(FolderVisibleCount));
        OnPropertyChanged(nameof(FolderHasMore));
        OnPropertyChanged(nameof(CanGoFolderBack));
        OnPropertyChanged(nameof(CanGoFolderForward));

        // 一覧を Recent Files の内容へ戻す。CloseLauncher と同じ理由で _pendingWork へ載せる。
        InvalidatePreload();

        var restore = _selectionBeforeFolderPanel;
        _selectionBeforeFolderPanel = null;

        var restoreFavorite = _favoriteSelectionBeforeFolderPanel;
        _favoriteSelectionBeforeFolderPanel = null;

        if (_favoritesBeforeFolderPanel)
        {
            // お気に入りから開いたなら、お気に入りへ戻す。Recent Files の検索を
            // 走らせると、寄り道から帰った先が別の一覧になる。
            //
            // **キーワードを消させない**。上でキーワードを戻したところなのに、
            // `OpenFavoritesAsync` の既定がそれを消していた。
            _favoritesBeforeFolderPanel = false;
            _pendingWork = RestoreFavoritesAfterFolderPanelAsync(restoreFavorite);
            return true;
        }

        var loadedCount = _loadedCountBeforeFolderPanel;
        _loadedCountBeforeFolderPanel = 0;

        _pendingWork = RestoreResultsAfterFolderPanelAsync(restore, loadedCount);
        return true;
    }

    /// <summary>
    /// お気に入りへ戻し、パネルを開いたときの選択へ戻す。
    /// </summary>
    /// <remarks>
    /// 絞り込みは <c>ReloadFavoritesAsync</c> が <see cref="SearchText"/> を見て当てるので、
    /// キーワードを持ち込むだけで一覧は開く前と同じになる。
    /// **選択は絞り込みの後に戻す。**絞り込みが先頭を選ぶので、先に選んでも上書きされる。
    /// </remarks>
    private async Task RestoreFavoritesAfterFolderPanelAsync(long? favoriteId)
    {
        await OpenFavoritesAsync(CancellationToken.None, keepSearchText: true).ConfigureAwait(true);

        if (favoriteId is not { } id)
        {
            return;
        }

        for (var i = 0; i < FavoriteResults.Count; i++)
        {
            if (FavoriteResults[i].Id == id)
            {
                SelectedIndex = i;
                OnPropertyChanged(nameof(CanOpenSelected));
                SelectionRestored?.Invoke();
                return;
            }
        }
    }

    /// <summary>
    /// 一覧を戻し、パネルを開いたときの選択へ戻す。
    /// </summary>
    /// <remarks>
    /// 検索が終わってから選び直す。**検索は選択を先頭へ置く**ので、先に選んでも上書きされる。
    /// 対象が見つからなければ検索が置いた選択のままにする（消えた対象は選べない）。
    /// <para>
    /// **検索は最初のページしか返さない**。開いた時点で追加読み込みの先の行を
    /// 選んでいたら、そのときに読んであった件数までは読み直して探す。
    /// </para>
    /// </remarks>
    private async Task RestoreResultsAfterFolderPanelAsync(string? targetPathKey, int loadedCount)
    {
        await SearchAsync(CancellationToken.None).ConfigureAwait(true);

        if (targetPathKey is not { Length: > 0 })
        {
            return;
        }

        var searched = 0;
        while (true)
        {
            for (var i = searched; i < Results.Count; i++)
            {
                if (Results[i].TargetPathKey == targetPathKey)
                {
                    SelectedIndex = i;
                    OnPropertyChanged(nameof(CanOpenSelected));
                    SelectionRestored?.Invoke();
                    return;
                }
            }

            searched = Results.Count;

            // 開いた時点で読んでいた件数まで来たら諦める。対象が消えていると、
            // ここで止めないと全件を読み切るまで続く。
            if (!_hasMore || Results.Count >= loadedCount)
            {
                return;
            }

            await LoadMoreAsync(CancellationToken.None).ConfigureAwait(true);

            // 待ったのが画面側の古い読み込み（戻す前の一覧に向けたもの）だと、捨てられて
            // 増えないことがある。**1 度だけ読み直す。**それでも増えなければ失敗とみなす。
            if (Results.Count == searched)
            {
                await LoadMoreAsync(CancellationToken.None).ConfigureAwait(true);
            }

            if (Results.Count == searched)
            {
                return;
            }
        }
    }

    /// <summary>知らせを出しておく長さ。</summary>
    public static readonly TimeSpan FolderNoticeDuration = TimeSpan.FromSeconds(3);

    /// <summary>
    /// いまの階層のパスをクリップボードへ写す（<c>Ctrl+Shift+C</c>）。
    /// </summary>
    /// <returns>写せたか。パネルを開いていなければ <c>false</c>。</returns>
    /// <remarks>
    /// <para>
    /// **写すのは省略前のパス全体。**画面に出ているのは読むための省略で、
    /// 貼り付け先では使えない。
    /// </para>
    /// <para>
    /// **成功も知らせる**。クリップボードは見えないので、何も出さないと
    /// 押せたかどうか確かめる手段が無い。失敗は同じ場所へ出す。
    /// </para>
    /// </remarks>
    public bool CopyFolderPath()
    {
        if (!CanUseFolderPath)
        {
            return false;
        }

        var copied = _clipboard?.TrySetText(FolderPath) == true;

        ShowFolderNotice(copied ? Messages.FolderPathCopied : Messages.FolderPathCopyFailed);
        return copied;
    }

    /// <summary>
    /// 選択している行のパスをクリップボードへ写す（<c>Ctrl+Alt+C</c>）。
    /// </summary>
    /// <returns>写せたか。選択が無ければ <c>false</c>。</returns>
    /// <remarks>
    /// <para>
    /// **<see cref="CopyFolderPath"/> とは対象が違う。**あちらは表示している階層で、
    /// こちらは行。ツールバーのボタンは階層のままなので、こちらはキーだけに置く。
    /// </para>
    /// <para>
    /// 知らせは同じ枠を使う。**押し間違えても同じ文面が出る**が、
    /// 文面を分けるとフッターの 1 行に収まらなくなる。写した中身はクリップボードで確かめられる。
    /// </para>
    /// </remarks>
    public bool CopySelectedFolderRowPath()
    {
        if (!IsFolderPanelOpen || SelectedFolderRow is not { } row)
        {
            return false;
        }

        var copied = _clipboard?.TrySetText(row.Path) == true;

        ShowFolderNotice(copied ? Messages.FolderPathCopied : Messages.FolderPathCopyFailed);
        return copied;
    }

    /// <summary>
    /// 知らせを出し、<see cref="FolderNoticeDuration"/> で消す予約を入れる。
    /// </summary>
    /// <remarks>
    /// **前の予約は取り消す。**続けて押されたときに、先の予約が後の知らせを消してしまう。
    /// 経過は <c>TimeProvider</c> で測る。実時間では待たない。
    /// </remarks>
    private void ShowFolderNotice(string message)
    {
        CancelFolderNoticeExpiry();

        FolderNotice = message;

        var expiry = new CancellationTokenSource();
        _folderNoticeExpiry = expiry;

        // **投げっぱなしにせず _pendingWork へ載せる。**載せないとテストから完了を待てない。
        // 走っている検索（デバウンス）を落とさないよう、置き換えではなく足し合わせる。
        _pendingWork = Task.WhenAll(_pendingWork, ExpireFolderNoticeAsync(expiry, expiry.Token));
    }

    private async Task ExpireFolderNoticeAsync(CancellationTokenSource source, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(FolderNoticeDuration, _timeProvider, cancellationToken).ConfigureAwait(true);

            // 待っている間に別の知らせへ差し替わっていたら、その知らせを消さない。
            if (ReferenceEquals(_folderNoticeExpiry, source))
            {
                FolderNotice = null;
                _folderNoticeExpiry = null;
            }
        }
        catch (OperationCanceledException)
        {
            // 先に消された（階層の移動・パネルを閉じた・次のコピー）。
        }
        finally
        {
            source.Dispose();
        }
    }

    /// <summary>
    /// 知らせを待たずに消す。
    /// </summary>
    /// <remarks>
    /// 階層を移ったときとパネルを閉じたときに呼ぶ。**件数が変わったのに古い知らせが
    /// 残っていると、どちらの階層の話か読めない。**
    /// </remarks>
    private void ClearFolderNotice()
    {
        CancelFolderNoticeExpiry();
        FolderNotice = null;
    }

    private void CancelFolderNoticeExpiry()
    {
        var expiry = _folderNoticeExpiry;
        _folderNoticeExpiry = null;

        if (expiry is null)
        {
            return;
        }

        try
        {
            expiry.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 直前に時間切れになっていた。
        }
    }

    /// <summary>親フォルダへ（<c>Alt+↑</c>）。ルートでは何も起きない。</summary>
    public async Task<bool> GoFolderUpAsync(CancellationToken cancellationToken = default)
    {
        if (!IsFolderPanelOpen || FolderPath.Length == 0)
        {
            return false;
        }

        if (CoreFolderPath.GetParent(FolderPath) is not { } parent)
        {
            return false;
        }

        // 移動先では元いたフォルダが選ばれる。`NavigateFolderAsync` が面倒を見る。
        await NavigateFolderAsync(parent, cancellationToken).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// 1 つ前へ戻る（<c>Alt+←</c>）。
    /// </summary>
    /// <remarks>**読み込み中でも受け付ける**。遅い場所へ入ったときに抜ける手段が要る。</remarks>
    public async Task<bool> GoFolderBackAsync(CancellationToken cancellationToken = default)
    {
        if (!IsFolderPanelOpen || _folderHistory.GoBack() is not { } path)
        {
            return false;
        }

        await NavigateFolderAsync(path, cancellationToken, pushHistory: false).ConfigureAwait(true);
        return true;
    }

    /// <summary>戻る前へ進む（<c>Alt+→</c>）。</summary>
    public async Task<bool> GoFolderForwardAsync(CancellationToken cancellationToken = default)
    {
        if (!IsFolderPanelOpen || _folderHistory.GoForward() is not { } path)
        {
            return false;
        }

        await NavigateFolderAsync(path, cancellationToken, pushHistory: false).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// 階層へ入る。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **入るたびに 1 回だけ列挙する**。並べ替え・絞り込み・追加読み込みは、
    /// 返ってきた配列の上で行う。
    /// </para>
    /// <para>
    /// **中止したときは表示を変えない。**途中までの配列は並べ替えが済んでおらず、
    /// 欠けていることも画面から読めない。中止前の階層のまま留まる。
    /// </para>
    /// </remarks>
    /// <param name="selectPath">
    /// 移動先で選ぶ項目。**渡さなければ「直前までいた階層」を選ぶ。**
    /// パネルを開いた直後だけは直前の階層が無いので、呼び出し側が渡す。
    /// </param>
    private async Task NavigateFolderAsync(
        string path,
        CancellationToken cancellationToken,
        bool pushHistory = true,
        string? selectPath = null)
    {
        if (_folderEnumerator is null)
        {
            return;
        }

        // 形を 1 つに揃える。混ざると履歴が同じ場所を 2 つ積む。
        path = CoreFolderPath.Normalize(path);

        // 知らせは階層に紐づく。移った先へ持ち越さない。
        ClearFolderNotice();

        CancelFolderLoad();

        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _folderLoad = source;
        var token = source.Token;

        var previousPath = FolderPath;
        var previousListing = _folderListing;

        FolderPath = path;
        FolderStatus = FolderPanelStatus.Loading;
        FolderLoadedCount = 0;
        FolderRows.Clear();
        SelectedIndex = -1;
        SearchText = string.Empty;

        var progress = new Progress<int>(count => FolderLoadedCount = count);

        try
        {
            var result = await _folderEnumerator
                .EnumerateAsync(path, progress, token)
                .ConfigureAwait(true);

            token.ThrowIfCancellationRequested();

            if (!result.Succeeded)
            {
                _folderListing = null;
                FolderStatus = FolderPanelStatus.Failed;
                OnPropertyChanged(nameof(FolderVisibleCount));
                OnPropertyChanged(nameof(FolderHasMore));
                return;
            }

            // **並べ替えはここで行う**。エクスプローラーと同じ規則にするため
            // Windows の API（`StrCmpLogicalW`）に依存し、`FolderListing`（Core）では行えない。
            //
            // **列挙側ではなくこちらへ置く。**あちらへ置くと、列挙の実装を差し替えたときに
            // 並びまで変わる。`FolderListing` を作るのはここ 1 か所なので、
            // どの列挙を使っても同じ並びになる。
            _folderListing = new FolderListing(
                FolderEntrySorter.Sort(result.Entries), ShowHiddenFolderItems);

            if (pushHistory)
            {
                _folderHistory.Push(path);
            }

            if (KeepFolderLocation)
            {
                _rememberedFolderPath = path;
            }

            // **移動先に「直前までいた階層」があれば、それを選ぶ**。エクスプローラーと同じ。
            //
            // 上がるとき（`Alt+↑`・「..」）と戻る／進むとき（`Alt+←` / `Alt+→`）で
            // 書き分けない。**どれも「さっきいた場所」を選ぶという 1 つの規則で足りる。**
            // 中へ入るときは直前の階層が親なので一覧に無く、先頭（「..」）のままになる。
            //
            // 開いた直後だけは直前の階層が無いので、呼び出し側が渡した対象を使う。
            //
            // 隠し指定や絞り込みで外れている場合もあるので、入ったかどうかを見てから選ぶ。
            var target = selectPath ?? previousPath;
            var selectable = target.Length > 0 && _folderListing.EnsureVisible(target);

            RefreshFolderRows(resetSelection: true);

            if (selectable)
            {
                SelectFolderRow(target);
            }
        }
        catch (OperationCanceledException)
        {
            // **自分がもう現役でなければ何も戻さない。**中止の理由は 2 つあり、どちらでも
            // 戻してはいけない。
            //
            // - 閉じられた: 戻すと閉じた後に階層と一覧が生き返り、次に開いたときへ漏れる。
            // - **新しい移動に追い越された**（`Alt+←` を読み込み中に押した場合など）:
            //   戻すと、いま表示している階層を古い値で上書きしてしまう。
            if (!IsFolderPanelOpen || !ReferenceEquals(_folderLoad, source))
            {
                return;
            }

            // 中止。中止前の階層へ戻す。
            _folderListing = previousListing;
            FolderPath = previousPath;
            FolderLoadedCount = 0;
            RefreshFolderRows(resetSelection: true);
        }
        finally
        {
            if (ReferenceEquals(_folderLoad, source))
            {
                _folderLoad = null;
            }

            source.Dispose();
            OnPropertyChanged(nameof(CanGoFolderBack));
            OnPropertyChanged(nameof(CanGoFolderForward));
        }
    }

    private void CancelFolderLoad()
    {
        var source = _folderLoad;
        _folderLoad = null;

        if (source is null)
        {
            return;
        }

        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 直前に完了していた。
        }
    }

    /// <summary>
    /// フォルダパネルの絞り込み。
    /// </summary>
    /// <remarks>
    /// **階層全体に効く。**読み込み済みの範囲だけを絞る形にすると、21 件目以降に一致する
    /// 項目が黙って出てこない。件数の多いフォルダほど壊れる。
    /// </remarks>
    private void FilterFolderRows(string filter)
    {
        if (_folderListing is null)
        {
            return;
        }

        _folderListing.SetFilter(filter);
        RefreshFolderRows(resetSelection: true);
    }

    /// <summary>次のページを出す。</summary>
    public bool LoadMoreFolderRows()
    {
        if (_folderListing?.LoadMore() != true)
        {
            return false;
        }

        RefreshFolderRows(resetSelection: false);
        return true;
    }

    /// <summary>
    /// 表示する行を作り直す。
    /// </summary>
    /// <remarks>
    /// **並ぶのは階層の中身だけ**。「..」の行は作らない。
    /// </remarks>
    private void RefreshFolderRows(bool resetSelection)
    {
        var previousIndex = SelectedIndex;

        FolderRows.Clear();

        if (_folderListing is not null)
        {
            foreach (var entry in _folderListing.Visible)
            {
                FolderRows.Add(entry);
            }
        }

        FolderStatus = ResolveFolderStatus();

        SelectedIndex = FolderRows.Count == 0
            ? -1
            : resetSelection
                ? 0
                : Math.Clamp(previousIndex, 0, FolderRows.Count - 1);

        OnPropertyChanged(nameof(FolderVisibleCount));
        OnPropertyChanged(nameof(FolderHasMore));
        OnPropertyChanged(nameof(CanOpenSelected));
        ResultsUpdated?.Invoke(true);
    }

    /// <summary>
    /// パスの合う行を選ぶ。見つからなければ何もしない（先頭のまま）。
    /// </summary>
    private void SelectFolderRow(string path)
    {
        var key = TextNormalizer.NormalizePath(path);

        for (var i = 0; i < FolderRows.Count; i++)
        {
            if (TextNormalizer.NormalizePath(FolderRows[i].Path) == key)
            {
                SelectedIndex = i;
                OnPropertyChanged(nameof(CanOpenSelected));
                return;
            }
        }
    }

    private FolderPanelStatus ResolveFolderStatus()
    {
        if (_folderListing is null)
        {
            return FolderPanelStatus.Failed;
        }

        // 「中身が空」と「絞り込みに当たらない」は別の状態。次にする操作が違う。
        if (_folderListing.VisibleCount == 0)
        {
            return FolderPanelStatus.Empty;
        }

        return _folderListing.MatchedCount == 0
            ? FolderPanelStatus.NoMatches
            : FolderPanelStatus.Ready;
    }

    /// <summary>
    /// 選択中の行を <c>Enter</c> で開く。
    /// </summary>
    /// <returns>
    /// ファイルを開こうとした場合はその結果。フォルダへ移動した場合と、行が無い場合は <c>null</c>。
    /// </returns>
    /// <remarks>
    /// **フォルダへの移動ではウィンドウを閉じない**（要件）。ファイルを開いて成功したときだけ閉じ、
    /// 併せて**覚えている場所を捨てる**。
    /// </remarks>
    public async Task<OperationResult?> ActivateFolderRowAsync()
    {
        if (SelectedFolderRow is not { } row)
        {
            return null;
        }

        if (row.IsFolder)
        {
            await NavigateFolderAsync(row.Path, CancellationToken.None).ConfigureAwait(true);
            return null;
        }

        return await OpenFolderTargetAsync(row, OpenMode.DefaultApplication).ConfigureAwait(true);
    }

    /// <summary>上から <paramref name="position"/> 番目（1 起点）を開く（<c>Alt+1</c>〜<c>Alt+5</c>）。</summary>
    /// <remarks>
    /// **先頭の実項目が 1 番目**。「..」を廃止したので、画面の番号とそのまま一致する。
    /// 以前は `Alt+1` が「親へ上がる」に取られていた。
    /// </remarks>
    public async Task<OperationResult?> ActivateFolderRowAtAsync(int position)
    {
        if (position < 1 || position > FolderRows.Count)
        {
            return null;
        }

        SelectedIndex = position - 1;
        OnPropertyChanged(nameof(CanOpenSelected));

        return await ActivateFolderRowAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// 選択中の行をエクスプローラーで開く（<c>Ctrl+Enter</c>）。
    /// </summary>
    /// <remarks>
    /// **結果一覧とは対象の決め方が違う。**フォルダならそのフォルダ、ファイルなら親フォルダ。
    /// 一覧側は常に親フォルダで、そちらは「使ったファイルの置き場所」を見る操作だった。
    /// ここでフォルダを選んでいるときに親を開くと、画面に出ている階層のさらに上が開く。
    /// </remarks>
    public async Task<OperationResult?> OpenFolderRowInExplorerAsync()
    {
        if (SelectedFolderRow is not { } row)
        {
            return null;
        }

        // フォルダは DefaultApplication で開く。フォルダを ShellExecute するとエクスプローラーが開く。
        var mode = row.IsFolder ? OpenMode.DefaultApplication : OpenMode.ParentFolder;
        return await OpenFolderTargetAsync(row, mode).ConfigureAwait(true);
    }

    /// <summary>
    /// **いま表示している階層**をエクスプローラーで開く（ツールバーの 5 つ目）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **`Ctrl+Enter`（<see cref="OpenFolderRowInExplorerAsync"/>）とは対象が違う。**
    /// あちらは選択している行で、こちらはパスの左に出ている階層そのもの。
    /// ツールバーの他の 3 つ（戻る・進む・親へ）がすべて「いまいる場所」に効くので、
    /// 同じ帯の中で対象を 2 種類にしない。
    /// </para>
    /// <para>
    /// **成功してもウィンドウは閉じない。**閉じるのはファイルを開いたときだけ（要件）。
    /// フォルダを見に行っただけで Spellbook が消えると、続きをたどれない。
    /// </para>
    /// </remarks>
    public async Task<OperationResult?> OpenCurrentFolderInExplorerAsync()
    {
        if (!CanUseFolderPath)
        {
            return null;
        }

        var path = FolderPath;

        return await RunOpenAsync(async () =>
        {
            var result = await RunWithTimeoutAsync(
                handedOff => _launcher.Open(path, TargetKind.Folder, OpenMode.DefaultApplication, handedOff),
                TextNormalizer.GetDisplayName(path)).ConfigureAwait(true);

            if (!result.Succeeded)
            {
                StatusMessage = Messages.OpenFailure(
                    result.Reason, TextNormalizer.GetDisplayName(path), result.Detail);
                Status = MainViewStatus.OpenFailed;
            }

            return result;
        }).ConfigureAwait(true);
    }

    private Task<OperationResult?> OpenFolderTargetAsync(FolderEntry row, OpenMode mode) =>
        RunOpenAsync(() => OpenFolderTargetCoreAsync(row, mode));

    private async Task<OperationResult> OpenFolderTargetCoreAsync(FolderEntry row, OpenMode mode)
    {
        {
            var result = await RunWithTimeoutAsync(
                handedOff => _launcher.Open(row.Path, row.Kind, mode, handedOff),
                row.Name).ConfigureAwait(true);

            if (result.Succeeded)
            {
                // 開けた時点でこの操作は終わっている。次に開くときの起点が「さっき開いた
                // ファイルの場所」であってほしいとは限らない。
                _rememberedFolderPath = null;

                StatusMessage = null;
                // 開く操作で閉じた回は、次の再表示で必ず初期化する。
                _hideCausedByOpen = true;
                HideRequested?.Invoke();
            }
            else
            {
                // パネルは閉じない。失敗理由だけを出す。
                StatusMessage = Messages.OpenFailure(result.Reason, row.Name, result.Detail);
                Status = MainViewStatus.OpenFailed;
            }

            return result;
        }
    }

    // ---- 再表示----

    /// <summary>
    /// 再表示時の初期化。既定モードへ戻し、選択を先頭へ戻す。
    /// </summary>
    /// <remarks>
    /// 入力欄は既定で空へ戻すが、設定「画面再表示時に検索キーワードをクリアしない」が
    /// 有効なら直前の検索語を残す。先読みが用意した内容と一致させるため、
    /// どちらも <see cref="TextForNextShow"/> を見る。
    /// </remarks>
    public async Task PrepareForShowAsync(CancellationToken cancellationToken = default)
    {
        var plan = PlanForShow();

        // **先読みが別の計画で用意していたら、作り直させる**。
        // 段 2（初期化タイマー）は時間で答えが変わるので、先読みの時点では「持ち越す」でも
        // 表示の時点では「初期化」になり得る。呼び出し側は `IsPreloaded` を見て用意し直す。
        if (_preparedPlan != plan)
        {
            InvalidatePreload();
        }

        if (plan == ReshowPlan.Initialize)
        {
            CloseFolderPanel(forget: true);
            await EnterModeAsync(DefaultMode, cancellationToken).ConfigureAwait(true);
        }

        SearchText = plan == ReshowPlan.Initialize ? string.Empty : SearchText;
        Hint = null;
        StatusMessage = IsReadOnly ? Messages.ReadOnlyMode : null;
        Status = MainViewStatus.Initial;
        SelectedIndex = VisibleRowCount > 0 ? 0 : -1;
    }

    /// <summary>
    /// いま画面に出ている一覧の件数。**モードで見る先が変わる**。
    /// </summary>
    /// <remarks>
    /// 既定モードを選べるようになるまでは、再表示の時点で必ず Recent Files だったため
    /// <c>Results.Count</c> を直接見ていた。既定がアプリやお気に入りだと、
    /// **空の <c>Results</c> を見て選択を外してしまう。**
    /// </remarks>
    private int VisibleRowCount =>
        IsFolderPanelOpen ? FolderRows.Count
        : CurrentMode switch
        {
            AppMode.Apps => AppResults.Count,
            AppMode.Favorites => FavoriteResults.Count,
            _ => Results.Count,
        };

    /// <summary>値が変わったときだけ通知する。**変わったかを返す**（追随する通知を足せるように）。</summary>
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
