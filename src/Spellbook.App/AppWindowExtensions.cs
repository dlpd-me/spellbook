using Microsoft.UI.Windowing;
using WinRT;

namespace Spellbook.App;

/// <summary><see cref="AppWindow"/> の補助。</summary>
internal static class AppWindowExtensions
{
    /// <summary>
    /// 通常のウィンドウの <see cref="OverlappedPresenter"/> を返す。別の種類なら <c>null</c>。
    /// </summary>
    /// <remarks>
    /// **<c>appWindow.Presenter is OverlappedPresenter</c> と書かない。**Native AOT では、
    /// <see cref="AppWindow.Presenter"/> が実際の型ではなく、宣言どおりの基底の型
    /// （<see cref="AppWindowPresenter"/>）の実体で返り、型の判定が黙って外れる。
    /// タイトルバーが出る、最前面にならない、といった形で現れ、例外にはならない（JIT では外れない）。
    /// 種類は <see cref="AppWindowPresenter.Kind"/> で見て、変換は <c>As</c> で行う。
    /// </remarks>
    public static OverlappedPresenter? GetOverlappedPresenter(this AppWindow appWindow) =>
        appWindow.Presenter is { Kind: AppWindowPresenterKind.Overlapped } presenter
            ? presenter.As<OverlappedPresenter>()
            : null;
}
