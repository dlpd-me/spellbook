using WinRT;

[assembly: GeneratedWinRTExposedExternalType(typeof(List<string>))]

namespace Spellbook.App;

/// <summary>
/// WinRT（XAML やピッカー）へ渡す文字列の一覧を作る。
/// </summary>
/// <remarks>
/// <para>
/// **コレクション式（<c>[".csv"]</c>）や <see cref="IReadOnlyList{T}"/> をそのまま WinRT へ渡さない。**
/// WinRT へ渡せるのは、CsWinRT が型ごとの vtable をソース生成したものだけ。コレクション式の実体は
/// <c>List&lt;string&gt;</c> や <c>string[]</c> になるが、書いた場所から読み取れないので生成の対象に入らない。
/// JIT では実行時に補われるが、Native AOT では渡した時点で例外になって落ちる
/// （ピッカーは <see cref="InvalidCastException"/>、<c>ItemsSource</c> は <see cref="ArgumentException"/>）。
/// </para>
/// <para>
/// ここでは実体を必ず <c>List&lt;string&gt;</c> にし、その公開をこのファイルの先頭の属性で明示する。
/// </para>
/// </remarks>
public static class WinRTStringList
{
    /// <summary>1 件だけの一覧。保存のピッカーの拡張子に使う。</summary>
    public static IList<string> Of(string value) => new List<string> { value };

    /// <summary>写しを作る。<c>ItemsSource</c> への束縛に使う。</summary>
    public static IList<string> From(IReadOnlyList<string> values) => new List<string>(values);
}
