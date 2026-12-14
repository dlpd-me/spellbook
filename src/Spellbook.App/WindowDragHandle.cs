using System.Runtime.Versioning;
using Microsoft.UI.Xaml.Controls;

namespace Spellbook.App;

/// <summary>
/// ウィンドウの掴み代。中身を包むだけの器。
/// </summary>
/// <remarks>
/// <para>
/// **カーソルは変えない**。以前は移動カーソル（<c>SizeAll</c>）へ変えていたが、
/// この要素はモードの切り替えとメニューも受け持つようになり、
/// 移動カーソルだと「掴んで動かす以外にできることが無い」と読めてしまう。
/// 動かせること自体は変わらない。
/// </para>
/// <para>
/// 包む側を派生させているのは、<c>Image</c> が <c>sealed</c> で派生できないため。
/// </para>
/// <para>
/// 実際にウィンドウを動かす処理は <see cref="MainWindow.OnAppIconPointerPressed"/> にある。
/// ここに置くと、この型がウィンドウの実装を知ることになるため。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public partial class WindowDragHandle : ContentControl
{
    public WindowDragHandle() =>
        // 掴み代であって操作対象ではない。キーボードのフォーカス順から外す。
        IsTabStop = false;
}
