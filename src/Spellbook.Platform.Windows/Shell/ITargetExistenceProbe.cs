using System.Runtime.Versioning;
using Spellbook.Core.Domain;

namespace Spellbook.Platform.Windows.Shell;

/// <summary>存在確認の結果。</summary>
public enum ExistenceResult
{
    Exists,
    Missing,

    /// <summary>
    /// 届かなかった。タイムアウト、または共有フォルダへ到達できなかった。
    /// </summary>
    /// <remarks>
    /// **「無い」ではない。**この値を <c>link_state</c> へ写してはいけない。
    /// </remarks>
    Inaccessible,

    /// <summary>
    /// 親をたどれず、存在を確かめられなかった。
    /// </summary>
    /// <remarks>
    /// <c>Inaccessible</c> と分けているのは、利用者へ出す理由が違うため。
    /// <c>link_state</c> を触らない点は同じ。
    /// </remarks>
    AccessDenied,
}

/// <summary>
/// 対象 1 件の存在確認。
/// </summary>
/// <remarks>
/// **確認するのは操作対象 1 件のみ。** 前後の項目や、同じ対象パスに集約された他レコードは確認しない。
/// 実装を差し替えられるようにしているのは、呼び出し回数をテストで数えるため。
/// </remarks>
public interface ITargetExistenceProbe
{
    ExistenceResult Check(string targetPath, TargetKind kind);
}

/// <summary>
/// ファイルシステムに問い合わせる実装。
/// </summary>
/// <remarks>
/// <para>
/// <c>File.Exists</c> / <c>Directory.Exists</c> はキャンセルできない。3 秒でタイムアウトしても
/// 待機スレッドは応答があるまで残るため、**スレッドプールではなく専用スレッド**で実行して放置する。
/// スレッドプールを使うと、応答のない UNC パスがワーカーを食い潰す。
/// </para>
/// <para>
/// 同時に走る存在確認は 1 件までに制限する。2 件目以降は前の確認が終わるまで待たせる。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class FileSystemExistenceProbe : ITargetExistenceProbe, IDisposable
{
    /// <summary>タイムアウト。</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeSpan _timeout;

    public FileSystemExistenceProbe(TimeSpan? timeout = null) => _timeout = timeout ?? Timeout;

    public ExistenceResult Check(string targetPath, TargetKind kind)
    {
        ArgumentNullException.ThrowIfNull(targetPath);

        // 同時実行は 1 件まで。2 件目以降は待たせる。
        _gate.Wait();
        try
        {
            return CheckCore(targetPath, kind, _timeout);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ExistenceResult CheckCore(string targetPath, TargetKind kind, TimeSpan timeout)
    {
        var completed = new ManualResetEventSlim(false);
        var result = ExistenceResult.Inaccessible;

        var thread = new Thread(() =>
        {
            try
            {
                // 判定は FileSystemProbe に一本化する。
                result = FileSystemProbe.Check(targetPath, kind);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 存在の有無は分からない。Missing にはしない。
                result = ExistenceResult.Inaccessible;
            }
            finally
            {
                completed.Set();
            }
        })
        {
            IsBackground = true,
            Name = "Spellbook.ExistenceProbe",
        };

        thread.Start();

        // タイムアウトしてもスレッドは止められない。放置して結果だけ諦める。
        // IsBackground = true なのでプロセスの終了は妨げない。
        return completed.Wait(timeout) ? result : ExistenceResult.Inaccessible;
    }

    public void Dispose() => _gate.Dispose();
}
