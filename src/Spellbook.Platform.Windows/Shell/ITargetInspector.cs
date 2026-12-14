using System.Runtime.Versioning;
using Spellbook.Core.Domain;

namespace Spellbook.Platform.Windows.Shell;

/// <summary>
/// 対象 1 件を見に行った結果。
/// </summary>
/// <param name="Existence">存在確認の結果。</param>
/// <param name="SizeBytes">
/// ファイルサイズ。フォルダ、存在しない対象、到達できなかった対象では <c>null</c>。
/// </param>
/// <param name="CreatedAt">対象の作成日時。確認できなかった場合は <c>null</c>。</param>
/// <param name="ModifiedAt">対象の更新日時。同上。</param>
/// <param name="AccessedAt">対象の最終アクセス日時。同上。</param>
/// <remarks>
/// 日時は**対象そのものから読む。**`.lnk` のヘッダにも同じ 3 つがあるが、あちらは
/// ショートカットが書き換わった時点のスナップショットで、現在の値とは限らない。
/// 要件が求めているのは対象ファイルの日時（要件「詳細パネル」）。
/// </remarks>
public sealed record TargetInspection(
    ExistenceResult Existence,
    long? SizeBytes,
    DateTimeOffset? CreatedAt = null,
    DateTimeOffset? ModifiedAt = null,
    DateTimeOffset? AccessedAt = null)
{
    /// <summary>到達できなかったときの結果。</summary>
    public static TargetInspection Inaccessible { get; } = new(ExistenceResult.Inaccessible, null);

    /// <summary>対象から読んだ日時を 1 つでも持っているか。</summary>
    public bool HasTimestamps => CreatedAt is not null || ModifiedAt is not null || AccessedAt is not null;
}

/// <summary>
/// 詳細パネルを開いたときに、対象 1 件の存在とサイズを取る。
/// </summary>
/// <remarks>
/// <para>
/// **確認するのは 1 件のみ。**<see cref="ITargetExistenceProbe"/> と同じ制約に従う。
/// 一覧の表示や検索からは呼ばない。呼び出し回数はテストで数える。
/// </para>
/// <para>
/// 存在確認とサイズ取得を 1 つの操作にまとめているのは、**2 回ファイルへ触りたくない**ため。
/// 分けると、確認とサイズで見ている瞬間がずれるうえ、遅いパスに 2 回待たされる。
/// </para>
/// </remarks>
public interface ITargetInspector
{
    TargetInspection Inspect(string targetPath, TargetKind kind);
}

/// <summary>
/// ファイルシステムに問い合わせる実装。
/// </summary>
/// <remarks>
/// <para>
/// タイムアウトと専用スレッドの扱いは <see cref="FileSystemExistenceProbe"/> と同じ理由による。
/// <c>File.Exists</c> と <c>FileInfo.Length</c> はキャンセルできず、応答のない UNC パスでは
/// スレッドが残る。スレッドプールを使うとワーカーを食い潰すため、専用スレッドで実行して放置する。
/// </para>
/// <para>
/// **フォルダのサイズは取らない**。配下の再帰列挙になり、1 件の確認では済まなくなる。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class FileSystemTargetInspector : ITargetInspector, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeSpan _timeout;

    public FileSystemTargetInspector(TimeSpan? timeout = null) =>
        _timeout = timeout ?? FileSystemExistenceProbe.Timeout;

    public TargetInspection Inspect(string targetPath, TargetKind kind)
    {
        ArgumentNullException.ThrowIfNull(targetPath);

        // 同時実行は 1 件まで。存在確認と同じ方針。
        _gate.Wait();
        try
        {
            return InspectCore(targetPath, kind, _timeout);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static TargetInspection InspectCore(string targetPath, TargetKind kind, TimeSpan timeout) =>
        TimeBoxedWork.Run(
            () =>
            {
                try
                {
                    // **先に存在を判定する**。`FileInfo.Exists` は届かなかった場合も
                    // `false` を返すので、それだけを見て `Missing` にすると、共有フォルダが
                    // 切れているあいだに詳細を開いただけで `link_state` が落ちる。
                    var existence = FileSystemProbe.Check(targetPath, kind);
                    if (existence != ExistenceResult.Exists)
                    {
                        return new TargetInspection(existence, null);
                    }

                    return kind == TargetKind.Folder
                        ? InspectFolder(targetPath)
                        : InspectFile(targetPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 存在は確かめられている。値だけが読めなかった。
                    return new TargetInspection(ExistenceResult.Exists, null);
                }
            },
            timeout,
            TargetInspection.Inaccessible,
            "Spellbook.TargetInspector");

    private static TargetInspection InspectFile(string targetPath)
    {
        var info = new FileInfo(targetPath);
        if (!info.Exists)
        {
            return new TargetInspection(ExistenceResult.Missing, null);
        }

        // 各値は Exists の後に読む。存在しない場合の例外を避けるため。
        return new TargetInspection(
            ExistenceResult.Exists,
            info.Length,
            info.CreationTime,
            info.LastWriteTime,
            info.LastAccessTime);
    }

    /// <summary>フォルダは日時だけ取る。サイズは配下の再帰列挙になるので取らない。</summary>
    private static TargetInspection InspectFolder(string targetPath)
    {
        var info = new DirectoryInfo(targetPath);
        if (!info.Exists)
        {
            return new TargetInspection(ExistenceResult.Missing, null);
        }

        return new TargetInspection(
            ExistenceResult.Exists,
            null,
            info.CreationTime,
            info.LastWriteTime,
            info.LastAccessTime);
    }

    public void Dispose() => _gate.Dispose();
}

/// <summary>
/// 打ち切れない同期処理を、専用スレッドで動かして時間で見切る。
/// </summary>
/// <remarks>
/// <para>
/// <c>File.Exists</c> や <c>FileInfo.Length</c> はキャンセルできない。応答のない UNC パスでは
/// 呼び出しが返らないため、待つ側だけを時間で打ち切り、**動いているスレッドは放置する**。
/// </para>
/// <para>
/// スレッドプールを使わないのは、返らない呼び出しがワーカーを食い潰すため。
/// <c>IsBackground = true</c> なのでプロセスの終了は妨げない。
/// </para>
/// </remarks>
internal static class TimeBoxedWork
{
    /// <summary>
    /// <paramref name="work"/> を専用スレッドで実行し、<paramref name="timeout"/> までに
    /// 終わらなければ <paramref name="onTimeout"/> を返す。
    /// </summary>
    public static T Run<T>(Func<T> work, TimeSpan timeout, T onTimeout, string threadName)
    {
        var completed = new ManualResetEventSlim(false);
        var result = onTimeout;

        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            finally
            {
                completed.Set();
            }
        })
        {
            IsBackground = true,
            Name = threadName,
        };

        thread.Start();

        return completed.Wait(timeout) ? result : onTimeout;
    }
}