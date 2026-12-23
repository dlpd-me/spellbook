using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Spellbook.Platform.Windows.Shell;

/// <summary>
/// 開いた対象を Windows の「最近使った項目」へ登録する。
/// </summary>
/// <remarks>
/// **抽象を挟むのはテストのため。**実装は OS の履歴を書き換えるので、
/// 単体テストから呼ぶと、実行した PC の Recent Files が汚れる。
/// </remarks>
public interface IRecentDocumentRegistrar
{
    /// <summary>登録する。</summary>
    /// <returns>登録できたか。**例外は投げない**（「開く」を失敗させない）。</returns>
    bool TryRegister(string targetPath);
}

/// <summary>
/// <c>SHAddToRecentDocs</c> で登録する実装。
/// </summary>
/// <remarks>
/// <para>
/// **Windows の Recent Files に載るのは、誰かがこの API を呼んだときだけ。**
/// エクスプローラーや共通ファイルダイアログ経由で開けばシェルが呼ぶが、
/// <c>ShellExecute</c> で渡しただけでは呼ばれない。開いた先のアプリが自分で
/// 呼ぶかどうかはアプリ次第で、Acrobat Reader のように呼ばないものがある
/// （利用者からの報告）。そのぶんを Spellbook が肩代わりする。
/// </para>
/// <para>
/// **戻り値の無い API なので、成否は分からない。**呼べたことだけを <c>true</c> で返す。
/// 失敗を知る手段が無いため、ここで嘘をつかないよう <c>TryRegister</c> の
/// 意味は「例外を出さずに呼べたか」に留める。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed partial class RecentDocumentRegistrar(ILogger<RecentDocumentRegistrar>? logger = null)
    : IRecentDocumentRegistrar
{
    /// <summary><c>pv</c> を Unicode のパス文字列として解釈させる（<c>SHARD_PATHW</c>）。</summary>
    private const uint ShardPathW = 0x00000003;

    private readonly ILogger _logger = logger ?? NullLogger<RecentDocumentRegistrar>.Instance;

    public bool TryRegister(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return false;
        }

        try
        {
            SHAddToRecentDocs(ShardPathW, targetPath);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // shell32 が無い環境は想定していないが、ここで落として「開く」を失敗させない。
            _logger.LogWarning(ex, "最近使った項目へ登録できませんでした: {Path}", targetPath);
            return false;
        }
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial void SHAddToRecentDocs(uint uFlags, string pv);
}
