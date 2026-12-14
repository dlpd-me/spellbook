using Spellbook.App.ViewModels;
using Spellbook.Core.Settings;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>キー操作の振り分けのテスト。</summary>
public sealed class KeyRouterTests
{
    private static readonly KeyRouter Default = new(new HotkeySettings());

    private static KeyGesture Gesture(string text)
    {
        Assert.True(HotKeyText.TryParse(text, out var gesture));
        return gesture;
    }

    [Theory]
    [InlineData("Enter", MainWindowCommand.OpenWithDefaultApp)]
    [InlineData("Ctrl+Enter", MainWindowCommand.OpenParentFolder)]
    [InlineData("Ctrl+Comma", MainWindowCommand.OpenSettings)]
    [InlineData("Escape", MainWindowCommand.CloseWindow)]
    [InlineData("Up", MainWindowCommand.MoveSelectionUp)]
    [InlineData("Down", MainWindowCommand.MoveSelectionDown)]
    public void DefaultBindings_AreResolved(string key, MainWindowCommand expected) =>
        Assert.Equal(expected, Default.Resolve(Gesture(key), hasResults: true));

    [Theory]
    [InlineData("Enter")]
    [InlineData("Ctrl+Enter")]
    [InlineData("Up")]
    [InlineData("Down")]
    public void WithoutResults_OpenAndMoveAreDisabled(string key)
    {
        // 結果 0 件のときは Enter / Ctrl+Enter を無効にする。
        Assert.Equal(MainWindowCommand.None, Default.Resolve(Gesture(key), hasResults: false));
    }

    // ---- 詳細パネル----

    [Fact]
    public void CtrlRight_OpensTheDetailPanel() =>
        Assert.Equal(
            MainWindowCommand.OpenDetail,
            Default.Resolve(Gesture("Ctrl+Right"), hasResults: true));

    [Fact]
    public void CtrlRight_DoesNothingWithoutResults() =>
        Assert.Equal(
            MainWindowCommand.None,
            Default.Resolve(Gesture("Ctrl+Right"), hasResults: false));

    [Fact]
    public void CtrlRight_StillWorksWhileThePanelIsOpen() =>
        // 閉じてから選択中の対象で開き直す。Esc を挟まずに隣を確かめられる。
        Assert.Equal(
            MainWindowCommand.OpenDetail,
            Default.Resolve(Gesture("Ctrl+Right"), hasResults: true, isDetailOpen: true));

    [Fact]
    public void CtrlLeft_ClosesOnlyWhenThePanelIsOpen()
    {
        // 上から順に「閉じる」。開いているものが無ければフォルダパネルを開く。
        Assert.Equal(
            MainWindowCommand.OpenFolderPanel,
            Default.Resolve(Gesture("Ctrl+Left"), hasResults: true));

        // 0 件では開く先が決まらない。
        Assert.Equal(MainWindowCommand.None, Default.Resolve(Gesture("Ctrl+Left"), hasResults: false));

        Assert.Equal(
            MainWindowCommand.CloseDetail,
            Default.Resolve(Gesture("Ctrl+Left"), hasResults: true, isDetailOpen: true));

        // 詳細パネルが開いていれば、そちらを閉じる側が優先（要件）。
        Assert.Equal(
            MainWindowCommand.CloseDetail,
            Default.Resolve(
                Gesture("Ctrl+Left"), hasResults: true, isDetailOpen: true, isFolderPanelOpen: true));

        // **開いている間の `Ctrl+←` は何もしない**。閉じるのは反対側。
        Assert.Equal(
            MainWindowCommand.None,
            Default.Resolve(Gesture("Ctrl+Left"), hasResults: true, isFolderPanelOpen: true));

        // アプリランチャーでは出さない。
        Assert.Equal(
            MainWindowCommand.None,
            Default.Resolve(Gesture("Ctrl+Left"), hasResults: true, isLauncherOpen: true));
    }

    [Fact]
    public void FolderPanel_RemapsEnterAndCtrlEnter()
    {
        // フォルダなら中へ入る。開く先の判断は ViewModel が持つ。
        Assert.Equal(
            MainWindowCommand.ActivateFolderRow,
            Default.Resolve(Gesture("Enter"), hasResults: true, isFolderPanelOpen: true));

        // **対象の決め方が一覧と違う**。フォルダならそのフォルダを開く。
        Assert.Equal(
            MainWindowCommand.OpenFolderRowInExplorer,
            Default.Resolve(Gesture("Ctrl+Enter"), hasResults: true, isFolderPanelOpen: true));

        // **出た向きと逆へ閉じる**。詳細パネルは開かない。
        Assert.Equal(
            MainWindowCommand.CloseFolderPanel,
            Default.Resolve(Gesture("Ctrl+Right"), hasResults: true, isFolderPanelOpen: true));
    }

    [Fact]
    public void FolderPanel_ClosesInTheOppositeDirectionFromTheDetailPanel()
    {
        // 左右対称であること。「パネルは出た向きと逆へ閉じる」の 1 つで覚えられる。
        Assert.Equal(
            MainWindowCommand.CloseFolderPanel,
            Default.Resolve(Gesture("Ctrl+Right"), hasResults: true, isFolderPanelOpen: true));

        Assert.Equal(
            MainWindowCommand.CloseDetail,
            Default.Resolve(Gesture("Ctrl+Left"), hasResults: true, isDetailOpen: true));

        // 開くほうは従来どおり。
        Assert.Equal(
            MainWindowCommand.OpenFolderPanel,
            Default.Resolve(Gesture("Ctrl+Left"), hasResults: true));

        Assert.Equal(
            MainWindowCommand.OpenDetail,
            Default.Resolve(Gesture("Ctrl+Right"), hasResults: true));
    }

    [Theory]
    [InlineData("Alt+Up", MainWindowCommand.GoFolderUp)]
    [InlineData("Alt+Down", MainWindowCommand.ActivateFolderRow)]
    [InlineData("Alt+Left", MainWindowCommand.GoFolderBack)]
    [InlineData("Alt+Right", MainWindowCommand.GoFolderForward)]
    public void FolderPanel_MapsTheNavigationKeys(string key, MainWindowCommand expected)
    {
        Assert.Equal(expected, Default.Resolve(Gesture(key), hasResults: true, isFolderPanelOpen: true));

        // 開いていない間は効かない。
        Assert.NotEqual(expected, Default.Resolve(Gesture(key), hasResults: true));
    }

    [Fact]
    public void FolderPanel_MapsCopyPathToCtrlShiftC()
    {
        // **`Ctrl+C` は検索欄の文字コピーで埋まっている**。奪わない。
        Assert.Equal(
            MainWindowCommand.CopyFolderPath,
            Default.Resolve(Gesture("Ctrl+Shift+C"), hasResults: true, isFolderPanelOpen: true));

        // 開いていない間は効かない。写すパスが無い。
        Assert.Equal(
            MainWindowCommand.None,
            Default.Resolve(Gesture("Ctrl+Shift+C"), hasResults: true));

        // `Ctrl+C` は素通りさせる（入力欄が処理する）。
        Assert.Equal(
            MainWindowCommand.None,
            Default.Resolve(Gesture("Ctrl+C"), hasResults: true, isFolderPanelOpen: true));
    }

    [Fact]
    public void FolderPanel_MapsCopySelectedPathToCtrlAltC()
    {
        // **階層のパス（Ctrl+Shift+C）とは対象が違う**。こちらは選択している行。
        Assert.Equal(
            MainWindowCommand.CopySelectedPath,
            Default.Resolve(Gesture("Ctrl+Alt+C"), hasResults: true, isFolderPanelOpen: true));

        // 開いていない間は効かない。
        Assert.Equal(
            MainWindowCommand.None,
            Default.Resolve(Gesture("Ctrl+Alt+C"), hasResults: true));

        // 2 つが取り違えられていないこと。
        Assert.Equal(
            MainWindowCommand.CopyFolderPath,
            Default.Resolve(Gesture("Ctrl+Shift+C"), hasResults: true, isFolderPanelOpen: true));
    }

    [Fact]
    public void Favorites_DoesNotOpenTheDetailPanel()
    {
        // **出す項目が Recent Files 固有**。お気に入りはどれも持たない。
        Assert.Equal(
            MainWindowCommand.None,
            Default.Resolve(Gesture("Ctrl+Right"), hasResults: true, isFavoritesOpen: true));
    }

    [Fact]
    public void Favorites_KeepsTheOtherKeys()
    {
        // アプリランチャーと違い、お気に入りは必ず実体のパスを持つ。
        Assert.Equal(
            MainWindowCommand.OpenParentFolder,
            Default.Resolve(Gesture("Ctrl+Enter"), hasResults: true, isFavoritesOpen: true));

        Assert.Equal(
            MainWindowCommand.OpenFolderPanel,
            Default.Resolve(Gesture("Ctrl+Left"), hasResults: true, isFavoritesOpen: true));

        Assert.Equal(
            MainWindowCommand.OpenWithDefaultApp,
            Default.Resolve(Gesture("Enter"), hasResults: true, isFavoritesOpen: true));
    }

    [Theory]
    [InlineData("Up", MainWindowCommand.ScrollDetailUp)]
    [InlineData("Down", MainWindowCommand.ScrollDetailDown)]
    public void ArrowKeys_ScrollThePanelInsteadOfMovingTheSelection(string key, MainWindowCommand expected)
    {
        // パネルを開いている間は一覧が出ていない。
        Assert.Equal(expected, Default.Resolve(Gesture(key), hasResults: true, isDetailOpen: true));
    }

    [Fact]
    public void EscapeStillResolvesToCloseWhileThePanelIsOpen()
    {
        // Esc の段はここでは決めない。どこまで閉じるかは MainWindow が順に試す。
        Assert.Equal(
            MainWindowCommand.CloseWindow,
            Default.Resolve(Gesture("Escape"), hasResults: true, isDetailOpen: true));
    }

    [Theory]
    [InlineData("Ctrl+Comma", MainWindowCommand.OpenSettings)]
    [InlineData("Escape", MainWindowCommand.CloseWindow)]
    public void WithoutResults_SettingsAndCloseStayEnabled(string key, MainWindowCommand expected)
    {
        // 設定を開くとウィンドウを閉じるは常時有効。
        Assert.Equal(expected, Default.Resolve(Gesture(key), hasResults: false));
    }

    [Theory]
    [InlineData("Tab")]
    [InlineData("A")]
    [InlineData("Ctrl+A")]
    [InlineData("F5")]
    public void UnmappedKeys_AreIgnored(string key) =>
        Assert.Equal(MainWindowCommand.None, Default.Resolve(Gesture(key), hasResults: true));

    [Fact]
    public void CustomBindings_AreHonoured()
    {
        // 割り当ては設定から読む。
        var router = new KeyRouter(new HotkeySettings
        {
            OpenWithDefaultApp = "Ctrl+O",
            OpenParentFolder = "Ctrl+Shift+O",
            OpenSettings = "F2",
            CloseWindow = "Ctrl+W",
        });

        Assert.Equal(MainWindowCommand.OpenWithDefaultApp, router.Resolve(Gesture("Ctrl+O"), true));
        Assert.Equal(MainWindowCommand.OpenParentFolder, router.Resolve(Gesture("Ctrl+Shift+O"), true));
        Assert.Equal(MainWindowCommand.OpenSettings, router.Resolve(Gesture("F2"), true));
        Assert.Equal(MainWindowCommand.CloseWindow, router.Resolve(Gesture("Ctrl+W"), true));

        // 既定の割り当ては効かなくなる。
        Assert.Equal(MainWindowCommand.None, router.Resolve(Gesture("Enter"), true));
    }

    [Fact]
    public void ArrowKeys_CannotBeRemapped()
    {
        // ↑ ↓ は変更不可。設定で別の操作に割り当てても上書きされない。
        var router = new KeyRouter(new HotkeySettings { CloseWindow = "Up" });

        Assert.Equal(MainWindowCommand.MoveSelectionUp, router.Resolve(Gesture("Up"), true));
    }

    // ---- Alt+1〜Alt+5 ----

    [Theory]
    [InlineData("Alt+Number1", 1)]
    [InlineData("Alt+Number2", 2)]
    [InlineData("Alt+Number3", 3)]
    [InlineData("Alt+Number4", 4)]
    [InlineData("Alt+Number5", 5)]
    public void OpenPosition_IsResolvedFromTheNumberRow(string key, int expected) =>
        Assert.Equal(expected, KeyRouter.ResolveOpenPosition(Gesture(key)));

    [Theory]
    [InlineData("Alt+NumberPad1", 1)]
    [InlineData("Alt+NumberPad5", 5)]
    public void OpenPosition_IsAlsoResolvedFromTheNumericKeypad(string key, int expected) =>
        Assert.Equal(expected, KeyRouter.ResolveOpenPosition(Gesture(key)));

    [Theory]
    [InlineData("Alt+Number6")]          // 範囲外の数字
    [InlineData("Alt+Number0")]
    [InlineData("Number1")]              // 修飾キーなし
    [InlineData("Ctrl+Number1")]         // 別の修飾キー
    [InlineData("Ctrl+Alt+Number1")]     // 修飾キーの追加
    [InlineData("Alt+Shift+Number1")]
    [InlineData("Alt+A")]
    [InlineData("Enter")]
    public void OtherKeys_HaveNoOpenPosition(string key) =>
        Assert.Null(KeyRouter.ResolveOpenPosition(Gesture(key)));

    [Fact]
    public void OpenPosition_DoesNotDependOnTheSettings()
    {
        // 変更不可なので設定を読まない。別の操作へ割り当てても奪われない。
        var router = new KeyRouter(new HotkeySettings { OpenSettings = "Alt+Number1" });

        Assert.Equal(1, KeyRouter.ResolveOpenPosition(Gesture("Alt+Number1")));
        Assert.Equal(MainWindowCommand.None, router.Resolve(Gesture("Alt+Number1"), hasResults: true));
    }

    [Theory]
    [InlineData("Alt+Number1")]
    [InlineData("Alt+Number5")]
    [InlineData("Alt+NumberPad3")]
    public void OpenPositionKeys_AreReservedAgainstRebinding(string key)
    {
        // 変更可能な 4 キーへ Alt+1〜5 を割り当てさせない。
        Assert.True(HotKeyText.ConflictsWithReserved(Gesture(key)));
    }

    [Fact]
    public void UnparsableBinding_IsIgnoredWithoutThrowing()
    {
        var router = new KeyRouter(new HotkeySettings { OpenSettings = "!!invalid!!" });

        Assert.Equal(MainWindowCommand.None, router.Resolve(Gesture("Ctrl+Comma"), true));
        Assert.Equal(MainWindowCommand.OpenWithDefaultApp, router.Resolve(Gesture("Enter"), true));
    }
}

/// <summary>設定表記と Win32 の割り当ての変換テスト。</summary>
public sealed class HotKeyConversionTests
{
    [Theory]
    [InlineData("Ctrl+Alt+Space")]
    [InlineData("Ctrl+Shift+F9")]
    // 修飾キーは Ctrl / Alt / Shift / Win の順に並べる。この順で書いたものだけが往復する。
    [InlineData("Alt+Win+K")]
    public void RoundTrip_PreservesTheText(string text)
    {
        Assert.True(HotKeyConversion.TryParseGlobal(text, out var binding));
        Assert.Equal(text, HotKeyConversion.Format(binding));
    }

    [Theory]
    [InlineData("Space")]      // 修飾キーなしはグローバルに使えない
    [InlineData("Win+A")]      // Win 単独の修飾は OS 予約と衝突しやすい
    [InlineData("garbage")]
    [InlineData("")]
    public void InvalidGlobalBindings_AreRejected(string text) =>
        Assert.False(HotKeyConversion.TryParseGlobal(text, out _));
}
