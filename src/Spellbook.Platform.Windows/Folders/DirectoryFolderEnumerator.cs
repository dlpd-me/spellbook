using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Core.Domain;
using Spellbook.Core.Folders;

namespace Spellbook.Platform.Windows.Folders;

/// <summary>
/// <see cref="DirectoryInfo.EnumerateFileSystemInfos()"/> による列挙。
/// </summary>
/// <remarks>
/// <para>
/// **1 件ずつ <c>stat</c> しない。**この API は Win32 の <c>FindFirstFile</c> /
/// <c>FindNextFile</c> を使うため、名前・属性・更新日時が 1 回のディレクトリ走査で揃う。
/// <c>File.GetLastWriteTime</c> などを項目ごとに呼ぶと、1 万件のフォルダで 1 万回の I/O になり、
/// ネットワーク上の場所ではそのまま待ち時間になる。
/// </para>
/// <para>
/// **対象の内容は読まない。**属性と日時だけを見る（要件）。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class DirectoryFolderEnumerator : IFolderEnumerator
{
    /// <summary>進捗を通知する間隔（件）。</summary>
    /// <remarks>
    /// 1 件ごとに通知すると、ローカルの高速なフォルダで UI スレッドへの投稿が数千回起きる。
    /// 遅い場所では 1 件が数十 ms かかるので、この粒度でも十分に動いて見える。
    /// </remarks>
    internal const int ProgressInterval = 50;

    private readonly ILogger _logger;

    public DirectoryFolderEnumerator(ILogger<DirectoryFolderEnumerator>? logger = null) =>
        _logger = logger ?? NullLogger<DirectoryFolderEnumerator>.Instance;

    public Task<FolderEnumerationResult> EnumerateAsync(
        string path,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        // 列挙は同期 API しかない。UI スレッドを止めないようスレッドプールへ逃がす。
        return Task.Run(() => Enumerate(path, progress, cancellationToken), cancellationToken);
    }

    private FolderEnumerationResult Enumerate(
        string path, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var entries = new List<FolderEntry>();

        try
        {
            var directory = new DirectoryInfo(path);

            foreach (var info in directory.EnumerateFileSystemInfos())
            {
                cancellationToken.ThrowIfCancellationRequested();

                // 属性の取得で個別に失敗する項目があっても、そこで列挙を止めない。
                // 1 件の読めない項目のためにフォルダ全体を「開けません」にはしない。
                try
                {
                    entries.Add(ToEntry(info));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "項目の属性を読めませんでした: {Path}", info.FullName);
                }

                if (entries.Count % ProgressInterval == 0)
                {
                    progress?.Report(entries.Count);
                }
            }

            progress?.Report(entries.Count);

            _logger.LogDebug(
                "フォルダを列挙しました: {Path}（{Count} 件、{Elapsed} ms）",
                path, entries.Count, stopwatch.ElapsedMilliseconds);

            // **並べ替えはここで行わない**。列挙の仕事は「1 階層を読むこと」で、
            // 並びを決めるのは `FolderListing` を作る側（`MainViewModel`）。
            // ここで並べると、列挙の実装を差し替えたときに並びまで変わる。
            return FolderEnumerationResult.Success(entries);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation(
                "フォルダの読み込みを中止しました: {Path}（{Count} 件まで）", path, entries.Count);

            // 中止は失敗ではない。呼び出し側が中止前の階層へ戻す。
            throw;
        }
        catch (Exception ex)
        {
            var reason = Classify(ex);
            _logger.LogWarning(ex, "フォルダを開けませんでした（{Reason}）: {Path}", reason, path);
            return FolderEnumerationResult.Failure(reason);
        }
    }

    private static FolderEntry ToEntry(FileSystemInfo info)
    {
        var attributes = info.Attributes;

        return FolderEntry.Create(
            info.FullName,
            attributes.HasFlag(FileAttributes.Directory) ? TargetKind.Folder : TargetKind.File,
            info.LastWriteTime,
            attributes.HasFlag(FileAttributes.Hidden) || attributes.HasFlag(FileAttributes.System),
            info.Name,

            // **同じ列挙から取れる。**`FileInfo` を列挙で得た場合、`Length` は
            // `FindFirstFile` が返した値を読むだけで、あらためてファイルへ触りにいかない。
            info is FileInfo file ? file.Length : null);
    }

    /// <summary>失敗の理由を分ける。**画面へは出さずログにだけ残す**。</summary>
    internal static FolderFailureReason Classify(Exception exception) => exception switch
    {
        DirectoryNotFoundException => FolderFailureReason.NotFound,
        FileNotFoundException => FolderFailureReason.NotFound,
        UnauthorizedAccessException => FolderFailureReason.AccessDenied,

        // ネットワーク上の場所は IOException（ERROR_BAD_NETPATH など）で落ちる。
        IOException io => IsNetworkError(io) ? FolderFailureReason.NetworkUnavailable : FolderFailureReason.Failed,

        _ => FolderFailureReason.Failed,
    };

    private static bool IsNetworkError(IOException exception) =>
        (exception.HResult & 0xFFFF) switch
        {
            // ERROR_BAD_NETPATH / ERROR_NETNAME_DELETED / ERROR_NETWORK_UNREACHABLE
            53 or 64 or 1231 => true,
            _ => false,
        };
}
