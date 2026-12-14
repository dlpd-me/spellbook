namespace Spellbook.App;

/// <summary>
/// クリップボードへ文字列を写す。
/// </summary>
/// <remarks>
/// <para>
/// **抽象を挟むのはテストのため。**実装は WinRT の
/// <c>Windows.ApplicationModel.DataTransfer.Clipboard</c> を叩くので、
/// UI スレッドとパッケージ環境が要る。ViewModel のテストからは呼べない。
/// </para>
/// <para>
/// 置き場所が <c>Spellbook.Platform.Windows</c> ではないのは、あちらの TFM が
/// <c>net10.0-windows</c>（版指定なし）で WinRT の API を参照できないため。
/// P/Invoke で書き直すこともできるが、この 1 機能のために
/// <c>OpenClipboard</c> 一式を持ち込む価値は無い。
/// </para>
/// </remarks>
public interface ITextClipboard
{
    /// <summary>写す。</summary>
    /// <returns>写せたか。**例外は投げない**。</returns>
    bool TrySetText(string text);
}
