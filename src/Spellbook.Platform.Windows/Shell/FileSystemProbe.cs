using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Spellbook.Core.Domain;

namespace Spellbook.Platform.Windows.Shell;

/// <summary>
/// 対象 1 件の存在を、Win32 のエラーコードまで見て判定する。
/// </summary>
/// <remarks>
/// <para>
/// **<c>File.Exists</c> / <c>Directory.Exists</c> は使わない。**あれは「開けたか」を
/// <c>bool</c> に潰してしまい、**共有フォルダへ届かなかった場合も <c>false</c> を返す**。
/// その値を <c>Missing</c> に写すと、ネットワークが切れているあいだに開こうとしただけで
/// <c>link_state</c> が <c>Missing</c> へ落ち、復旧しても既定の一覧から消えたままになる。
/// </para>
/// <para>
/// <c>GetFileAttributesW</c> なら失敗の理由が残る。**「無い」と言い切れるエラーだけを
/// <see cref="ExistenceResult.Missing"/> にし、それ以外は判定しない**（既定は
/// <see cref="ExistenceResult.Inaccessible"/>）。判定しなかった場合、呼び出し側は
/// <c>link_state</c> を触らない。
/// </para>
/// <para>
/// **判定の規則はこの 1 か所だけに置く。**存在確認は「開く」（<see cref="ShellLauncher"/>）と
/// 詳細パネル（<see cref="TargetInspector"/>）の 2 経路から呼ばれるので、
/// 別々に書くと片方だけが直った状態になる（<c>HiddenRuleMatcher</c> と同じ考え方）。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal static class FileSystemProbe
{
    /// <summary>
    /// 対象の存在を確かめる。**ファイルシステムへの問い合わせは 1 回だけ。**
    /// </summary>
    /// <param name="targetPath">対象パス。</param>
    /// <param name="kind">期待する種別。**種別が食い違えば <c>Missing</c>**（元の実装と同じ）。</param>
    public static ExistenceResult Check(string targetPath, TargetKind kind)
    {
        var attributes = GetFileAttributesW(targetPath);
        if (attributes != InvalidFileAttributes)
        {
            var isDirectory = (attributes & FileAttributeDirectory) != 0;
            return isDirectory == (kind == TargetKind.Folder)
                ? ExistenceResult.Exists
                : ExistenceResult.Missing;
        }

        return Classify(Marshal.GetLastWin32Error());
    }

    /// <summary>
    /// <c>GetFileAttributesW</c> の失敗理由を <see cref="ExistenceResult"/> へ写す。
    /// </summary>
    /// <remarks>
    /// **列挙するのは「無い」と言い切れるものだけ。**ここに挙げていないエラー
    /// （<c>ERROR_BAD_NETPATH</c> 53、<c>ERROR_NETWORK_UNREACHABLE</c> 1231、
    /// <c>ERROR_SEM_TIMEOUT</c> 121、<c>ERROR_LOGON_FAILURE</c> 1326 など）は、
    /// 対象が消えたのか届かなかったのかを区別できないので判定しない。
    /// **新しいエラーを見つけても、意味を確かめずにこの一覧へ足さない。**
    /// </remarks>
    internal static ExistenceResult Classify(int error) => error switch
    {
        ErrorFileNotFound or ErrorPathNotFound or ErrorInvalidName or ErrorBadPathname or ErrorDirectory
            => ExistenceResult.Missing,

        // 親をたどれなかった。対象があるかどうかは分からない。
        ErrorAccessDenied => ExistenceResult.AccessDenied,

        _ => ExistenceResult.Inaccessible,
    };

    private const uint InvalidFileAttributes = 0xFFFFFFFF;
    private const uint FileAttributeDirectory = 0x00000010;

    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorInvalidName = 123;
    private const int ErrorBadPathname = 161;
    private const int ErrorDirectory = 267;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string lpFileName);
}
