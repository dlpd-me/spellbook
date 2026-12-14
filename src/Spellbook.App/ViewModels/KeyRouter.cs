using Spellbook.Core.Settings;

namespace Spellbook.App.ViewModels;

/// <summary>メイン画面のキー操作。</summary>
public enum MainWindowCommand
{
    None,

    /// <summary>選択中の対象を既定アプリで開く。</summary>
    OpenWithDefaultApp,

    /// <summary>選択中の対象の親フォルダを開く。</summary>
    OpenParentFolder,

    /// <summary>設定画面を開く。</summary>
    OpenSettings,

    /// <summary>ウィンドウを非表示にする。プロセスは終了しない。</summary>
    CloseWindow,

    /// <summary>選択を上へ。</summary>
    MoveSelectionUp,

    /// <summary>選択を下へ。</summary>
    MoveSelectionDown,

    /// <summary>選択中の対象の詳細パネルを開く。</summary>
    OpenDetail,

    /// <summary>詳細パネルを閉じる。</summary>
    CloseDetail,

    /// <summary>詳細パネルを上へスクロールする。</summary>
    ScrollDetailUp,

    /// <summary>詳細パネルを下へスクロールする。</summary>
    ScrollDetailDown,

    /// <summary>フォルダパネルを開く。</summary>
    OpenFolderPanel,

    /// <summary>フォルダパネルを閉じる。読み込み中なら中止する。</summary>
    CloseFolderPanel,

    /// <summary>選択中の行を開く。フォルダなら中へ入る（フォルダパネル）。</summary>
    ActivateFolderRow,

    /// <summary>選択中の行をエクスプローラーで開く（フォルダパネル）。</summary>
    OpenFolderRowInExplorer,

    /// <summary>親フォルダへ（<c>Alt+↑</c>）。</summary>
    GoFolderUp,

    /// <summary>履歴を 1 つ前へ（<c>Alt+←</c>）。</summary>
    GoFolderBack,

    /// <summary>履歴を 1 つ先へ（<c>Alt+→</c>）。</summary>
    GoFolderForward,

    /// <summary>いまの階層のパスをコピーする（<c>Ctrl+Shift+C</c>）。</summary>
    CopyFolderPath,

    /// <summary>選択している行のパスをコピーする（<c>Ctrl+Alt+C</c>）。</summary>
    CopySelectedPath,
}

/// <summary>
/// キー入力を操作へ振り分ける。
/// </summary>
/// <remarks>
/// <para>
/// **<c>KeyboardAccelerator</c> は使わない。** 動的な差し替えが扱いにくく、検索欄に
/// フォーカスがある状態での <c>↑</c> <c>↓</c> も自前処理が要るため、
/// メイン画面の <c>KeyDown</c> で一元的に判定する。
/// </para>
/// <para>
/// 割り当ては設定から読む。変更時は作り直して差し替える。
/// </para>
/// </remarks>
public sealed class KeyRouter
{
    private const uint VirtualKeyUp = 0x26;
    private const uint VirtualKeyDown = 0x28;

    // 詳細パネルの開閉。左右の位置関係で決めているので変更させない。
    private const uint VirtualKeyLeft = 0x25;
    private const uint VirtualKeyRight = 0x27;


    /// <summary><c>C</c>。パスのコピー。</summary>
    private const uint VirtualKeyC = 0x43;

    // 上段の数字とテンキーの両方を受ける。範囲は MaxOpenPosition から決める。
    private const uint VirtualKey1 = 0x31;
    private const uint VirtualKeyNumPad1 = 0x61;

    /// <summary>位置で開けるのは上位 5 件まで。</summary>
    /// <remarks>
    /// 行頭に出す番号の上限（<c>RowPresentation.PositionLabel</c>）と、受け付けるキーの範囲は
    /// この 1 つから決める。片方だけ動くと、押せないキーの番号が画面に出る。
    /// </remarks>
    public const int MaxOpenPosition = 5;

    private readonly KeyGesture? _openWithDefaultApp;
    private readonly KeyGesture? _openParentFolder;
    private readonly KeyGesture? _openSettings;
    private readonly KeyGesture? _closeWindow;

    public KeyRouter(HotkeySettings hotkeys)
    {
        ArgumentNullException.ThrowIfNull(hotkeys);

        _openWithDefaultApp = Parse(hotkeys.OpenWithDefaultApp);
        _openParentFolder = Parse(hotkeys.OpenParentFolder);
        _openSettings = Parse(hotkeys.OpenSettings);
        _closeWindow = Parse(hotkeys.CloseWindow);
    }

    private static KeyGesture? Parse(string text) =>
        HotKeyText.TryParse(text, out var gesture) ? gesture : null;

    /// <summary>
    /// キー入力に対応する操作を返す。
    /// </summary>
    /// <param name="gesture">押されたキー。</param>
    /// <param name="hasResults">結果が 1 件以上あるか。0 件のときは開く操作を無効にする。</param>
    /// <param name="isDetailOpen">詳細パネルを開いているか。</param>
    /// <param name="isLauncherOpen">
    /// アプリランチャーを表示しているか。表示中は `Ctrl+Enter` と `Ctrl+→`・`Ctrl+←` を
    /// 出さない。実体のパスを持たない項目があり、行によって押せたり押せなかったりするため。
    /// </param>
    /// <param name="isFolderPanelOpen">
    /// フォルダパネルを表示しているか。表示中は <c>Enter</c> と
    /// <c>Ctrl+Enter</c> の行き先が変わり、<c>Ctrl+→</c>（詳細パネル）は出さない。
    /// </param>
    /// <param name="isFavoritesOpen">
    /// お気に入りを表示しているか。表示中は **<c>Ctrl+→</c>（詳細パネル）を
    /// 出さない**。`Ctrl+Enter` と `Ctrl+←` はアプリランチャーと違って出す
    /// （お気に入りは必ず実体のパスを持つ）。
    /// </param>
    public MainWindowCommand Resolve(
        KeyGesture gesture,
        bool hasResults,
        bool isDetailOpen = false,
        bool isLauncherOpen = false,
        bool isFolderPanelOpen = false,
        bool isFavoritesOpen = false)
    {
        // フォルダパネルの移動キー（Alt+↑ / Alt+← / Alt+→）。開いている間だけ効く。
        // Alt+1〜Alt+5 とは押すキーが重ならないので、どちらを先に見てもよい。
        if (isFolderPanelOpen && gesture.Modifiers == KeyModifiers.Alt)
        {
            switch (gesture.VirtualKey)
            {
                case VirtualKeyUp:
                    return MainWindowCommand.GoFolderUp;
                case VirtualKeyDown:
                    return MainWindowCommand.ActivateFolderRow;
                case VirtualKeyLeft:
                    return MainWindowCommand.GoFolderBack;
                case VirtualKeyRight:
                    return MainWindowCommand.GoFolderForward;
            }
        }

        // **パスのコピーは 2 つある**。どちらもフォルダパネルを
        // 開いている間だけ効く（他の画面には写すパスが無い）。
        //
        // - `Ctrl+Shift+C` … いま表示している階層（ツールバーのボタンと同じ対象）
        // - `Ctrl+Alt+C`   … 選択している行
        //
        // `Ctrl+C` はどちらにも使わない。検索欄の文字コピーで埋まっており、
        // 奪うと打った絞り込み語を写せなくなる。
        if (isFolderPanelOpen && gesture.VirtualKey == VirtualKeyC)
        {
            if (gesture.Modifiers == (KeyModifiers.Control | KeyModifiers.Shift))
            {
                return MainWindowCommand.CopyFolderPath;
            }

            if (gesture.Modifiers == (KeyModifiers.Control | KeyModifiers.Alt))
            {
                return MainWindowCommand.CopySelectedPath;
            }
        }

        // ↑ ↓ は変更不可。検索欄にフォーカスがあっても一覧の選択を動かす。
        //
        // パネルを開いている間は、検索欄にフォーカスがあれば ↑ ↓ をパネルのスクロールに使う。
        // 一覧の選択を動かしたいときは Tab で一覧へフォーカスを移す。そのときは
        // ListView が ↑ ↓ を先に消費するため、ここまで来ない（RootGrid の購読は
        // handledEventsToo ではない）。
        if (gesture.Modifiers == KeyModifiers.None)
        {
            switch (gesture.VirtualKey)
            {
                case VirtualKeyUp:
                    return isDetailOpen
                        ? MainWindowCommand.ScrollDetailUp
                        : hasResults ? MainWindowCommand.MoveSelectionUp : MainWindowCommand.None;
                case VirtualKeyDown:
                    return isDetailOpen
                        ? MainWindowCommand.ScrollDetailDown
                        : hasResults ? MainWindowCommand.MoveSelectionDown : MainWindowCommand.None;
            }
        }

        // Ctrl+→ / Ctrl+← は左右の位置関係で決める。設定より先に見る。
        // 一覧を起点に、右が詳細パネル。開いていれば ← が閉じる側になる。
        //
        // **開いていても Ctrl+→ は効く。**選択を変えてから押し直すと、いまのパネルを閉じて
        // 選択中の対象で開き直す。無効にすると、隣の項目を見るのに
        // Esc を挟む必要が出て、連続して確かめられない。
        // アプリランチャーでは詳細パネルを開けない。左右とも何もしない。
        if (gesture.Modifiers == KeyModifiers.Control && !isLauncherOpen)
        {
            switch (gesture.VirtualKey)
            {
                case VirtualKeyRight:
                    // **フォルダパネルは右へ閉じる**。左から出したものは右へ引っ込める。
                    // 詳細パネルを開かないのは、表示項目が Recent Files 前提で、たどっている
                    // 途中の項目には当てはまらないため。
                    if (isFolderPanelOpen)
                    {
                        return MainWindowCommand.CloseFolderPanel;
                    }

                    // **お気に入りでも詳細パネルは出さない**。出す項目が
                    // Recent Files 固有で、お気に入りはどれも持たない。
                    if (isFavoritesOpen)
                    {
                        return MainWindowCommand.None;
                    }

                    return hasResults ? MainWindowCommand.OpenDetail : MainWindowCommand.None;

                case VirtualKeyLeft:
                    // 詳細パネルは右にあるので、左が閉じる操作になる。
                    if (isDetailOpen)
                    {
                        return MainWindowCommand.CloseDetail;
                    }

                    // **開いている間の `Ctrl+←` は何もしない**。もう出ているものを
                    // 出す操作に意味が無く、閉じる操作は反対側（`Ctrl+→`）が持っている。
                    return !isFolderPanelOpen && hasResults
                        ? MainWindowCommand.OpenFolderPanel
                        : MainWindowCommand.None;
            }
        }

        // Alt+1〜Alt+5 は位置指定で開く専用。設定で別の操作へ割り当てられていても
        // 奪わせない。設定画面は ReservedGestures で弾くが、settings.json を手で書き換えた場合に
        // ここを通る。↑ ↓ と同じく、設定を見る前に判定する。
        if (ResolveOpenPosition(gesture) is not null)
        {
            return MainWindowCommand.None;
        }

        // 開く操作は結果が 1 件以上あるときだけ有効。
        if (gesture == _openWithDefaultApp)
        {
            if (!hasResults)
            {
                return MainWindowCommand.None;
            }

            // フォルダパネルではフォルダなら中へ入る。開く先の判断は ViewModel が持つ。
            return isFolderPanelOpen
                ? MainWindowCommand.ActivateFolderRow
                : MainWindowCommand.OpenWithDefaultApp;
        }

        if (gesture == _openParentFolder)
        {
            // アプリランチャーでは出さない。実体のパスを持たない項目がある。
            if (!hasResults || isLauncherOpen)
            {
                return MainWindowCommand.None;
            }

            // **フォルダパネルでは対象の決め方が違う**。フォルダを選んでいれば
            // そのフォルダを開く。一覧側は常に親フォルダ。
            return isFolderPanelOpen
                ? MainWindowCommand.OpenFolderRowInExplorer
                : MainWindowCommand.OpenParentFolder;
        }

        // 設定と非表示は常時有効。
        if (gesture == _openSettings)
        {
            return MainWindowCommand.OpenSettings;
        }

        if (gesture == _closeWindow)
        {
            return MainWindowCommand.CloseWindow;
        }

        return MainWindowCommand.None;
    }

    /// <summary>
    /// <c>Alt+1</c>〜<c>Alt+5</c> を一覧の位置（1〜5）へ対応させる。
    /// </summary>
    /// <param name="gesture">押されたキー。</param>
    /// <returns>位置。対象のキーでなければ <c>null</c>。</returns>
    /// <remarks>
    /// <para>
    /// **変更不可のキーなので設定を見ない**。<see langword="static"/> なのはそのため。
    /// </para>
    /// <para>
    /// 結果の件数はここで見ない。**押されたキーが <c>Alt+1</c>〜<c>Alt+5</c> であること**と
    /// **その位置に項目があること**は別の判定で、前者だけで <c>Handled</c> を立てる必要がある。
    /// 立てないと <c>Alt</c> の押下が OS のメニュー起動として処理され、通知音が鳴る。
    /// 件数の判定は <c>MainViewModel.OpenAtAsync</c> が行う。
    /// </para>
    /// </remarks>
    public static int? ResolveOpenPosition(KeyGesture gesture)
    {
        if (gesture.Modifiers != KeyModifiers.Alt)
        {
            return null;
        }

        return PositionOf(gesture.VirtualKey, VirtualKey1)
            ?? PositionOf(gesture.VirtualKey, VirtualKeyNumPad1);

        static int? PositionOf(uint virtualKey, uint first) =>
            virtualKey >= first && virtualKey < first + MaxOpenPosition
                ? (int)(virtualKey - first) + 1
                : null;
    }
}
