namespace Spellbook.Core.Settings;

/// <summary>
/// メイン画面が表示するモード（要件「モードと既定モード」）。
/// </summary>
/// <remarks>
/// <para>
/// 3 つは一覧の情報源が違うだけで、ウィンドウも入力欄も同じものを使う。**相互に排他で、
/// 同時に 2 つは立たない。**フォルダパネルと詳細パネルはモードではなく、モードの上に重ねる。
/// </para>
/// <para>
/// 設定 <c>general.defaultMode</c> の値としても使う。名前は JSON へそのまま出るため、
/// **並びを変えても値は変えない**（数値ではなく文字列で書き出す）。
/// </para>
/// </remarks>
public enum AppMode
{
    /// <summary>Recent Files の一覧（<c>/recent</c>）。既定モードの初期値。</summary>
    RecentFiles,

    /// <summary>アプリランチャー（<c>//</c>）。</summary>
    Apps,

    /// <summary>お気に入り（<c>/favorites</c>）。</summary>
    Favorites,
}
