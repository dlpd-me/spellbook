using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Windows.ApplicationModel.DataTransfer;

namespace Spellbook.App;

/// <summary>
/// WinRT のクリップボード。
/// </summary>
/// <remarks>
/// **UI スレッドから呼ぶこと。**<c>Clipboard.SetContent</c> はスレッドを選ぶ。
/// 失敗の理由は文面に入れず、ログへ残す。掴んでいる別のアプリが原因のことが多く、
/// 利用者にできるのは押し直すことだけ。
/// </remarks>
internal sealed class WindowsTextClipboard(ILogger<WindowsTextClipboard>? logger = null) : ITextClipboard
{
    private readonly ILogger _logger = logger ?? NullLogger<WindowsTextClipboard>.Instance;

    public bool TrySetText(string text)
    {
        try
        {
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetText(text);
            Clipboard.SetContent(package);

            // **後始末をしないと、アプリを閉じた時点で中身が消える。**
            // 貼り付け先が後から取りに来ても間に合うよう、OS 側へ確定させる。
            Clipboard.Flush();
            return true;
        }
        catch (Exception ex)
        {
            // 他のアプリがクリップボードを掴んでいると失敗する。落とすほどのことではない。
            _logger.LogWarning(ex, "パスをクリップボードへ写せませんでした。");
            return false;
        }
    }
}
