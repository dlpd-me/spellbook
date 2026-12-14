using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Core.Domain;
using Spellbook.Core.ShellLinks;

namespace Spellbook.Platform.Windows.Sync;

/// <summary>1 件の読み取り結果。</summary>
/// <param name="Entry">読み取れた場合のレコード。読み取り不可なら <c>null</c>。</param>
/// <param name="ShortcutPath">対象の <c>.lnk</c>。</param>
/// <param name="Error">読み取り不可の理由。成功なら <see cref="ShellLinkReadError.None"/>。</param>
public sealed record ShortcutReadResult(RecentEntry? Entry, string ShortcutPath, ShellLinkReadError Error)
{
    public bool IsSuccess => Entry is not null;
}

/// <summary>
/// Recent フォルダ直下の <c>.lnk</c> を列挙して読み取る。
/// </summary>
/// <remarks>
/// <para>
/// 対象は直下の <c>.lnk</c> のみ。サブフォルダ（<c>AutomaticDestinations</c> /
/// <c>CustomDestinations</c>）は対象外。
/// </para>
/// <para>
/// <c>shortcut_created_at</c> / <c>shortcut_modified_at</c> はフォルダ列挙で得た
/// <see cref="FileInfo"/> から取る。<c>.lnk</c> の内容を読む前に確定するため追加の I/O は発生しない。
/// </para>
/// <para>
/// 対象ファイル本体へは触れない。Target パスの解決も存在確認もしない。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class RecentFolderScanner
{
    /// <summary>読み取りの並列度。</summary>
    public const int ReadParallelism = 4;

    private readonly string _folderPath;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    /// <param name="folderPath">監視対象のフォルダ。テストのため注入可能にしている。</param>
    public RecentFolderScanner(
        string folderPath,
        TimeProvider? timeProvider = null,
        ILogger<RecentFolderScanner>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);

        _folderPath = folderPath;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<RecentFolderScanner>.Instance;
    }

    /// <summary>既定の Recent フォルダ（<c>%APPDATA%\Microsoft\Windows\Recent</c>）。</summary>
    public static string DefaultFolderPath =>
        Environment.GetFolderPath(Environment.SpecialFolder.Recent);

    /// <summary>直下の <c>.lnk</c> をすべて読み取る。読み取り不可の 1 件はスキップして継続する。</summary>
    public async Task<IReadOnlyList<ShortcutReadResult>> ScanAsync(CancellationToken cancellationToken = default)
    {
        var files = EnumerateShortcuts().ToArray();
        var results = new ShortcutReadResult[files.Length];

        await Parallel.ForAsync(
            0,
            files.Length,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = ReadParallelism,
                CancellationToken = cancellationToken,
            },
            (index, token) =>
            {
                results[index] = Read(files[index]);
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);

        return results;
    }

    /// <summary>読み取れたレコードだけを取り出す。</summary>
    public async Task<IReadOnlyList<RecentEntry>> ScanEntriesAsync(CancellationToken cancellationToken = default)
    {
        var results = await ScanAsync(cancellationToken).ConfigureAwait(false);
        return [.. results.Where(r => r.IsSuccess).Select(r => r.Entry!)];
    }

    /// <summary>直下の <c>.lnk</c> を列挙する。サブフォルダは対象外。</summary>
    private IEnumerable<FileInfo> EnumerateShortcuts()
    {
        DirectoryInfo directory;
        try
        {
            directory = new DirectoryInfo(_folderPath);
            if (!directory.Exists)
            {
                // 監視対象フォルダそのものの存在確認。DB のパスに対する存在確認ではないため
                // 要件の禁止事項には当たらない。
                _logger.LogWarning("Recent フォルダが見つかりません: {Path}", _folderPath);
                return [];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Recent フォルダを開けません: {Path}", _folderPath);
            return [];
        }

        try
        {
            return directory.EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                .Where(f => IsShortcut(f.Name))
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Recent フォルダを列挙できません: {Path}", _folderPath);
            return [];
        }
    }

    /// <summary>拡張子が <c>.lnk</c> か。大文字小文字を区別しない。</summary>
    public static bool IsShortcut(string fileName) =>
        Path.GetExtension(fileName).Equals(".lnk", StringComparison.OrdinalIgnoreCase);

    /// <summary>1 件を読み取る。例外は投げず結果型で返す。</summary>
    public ShortcutReadResult Read(FileInfo file)
    {
        ArgumentNullException.ThrowIfNull(file);

        try
        {
            var bytes = ReadAllBytesShared(file.FullName);
            var result = ShellLinkReader.Read(bytes, RecentEntryMapper.SystemAnsiEncoding);

            if (!result.IsSuccess)
            {
                _logger.LogDebug("読み取り不可の .lnk をスキップしました（{Error}）: {Path}", result.Error, file.FullName);
                return new ShortcutReadResult(null, file.FullName, result.Error);
            }

            var entry = RecentEntryMapper.ToEntry(
                result.Data,
                file.FullName,
                new DateTimeOffset(file.CreationTime),
                new DateTimeOffset(file.LastWriteTime),
                _timeProvider.GetLocalNow());

            return new ShortcutReadResult(entry, file.FullName, ShellLinkReadError.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // ロック・権限・削除済み。DB は変更せずログへ記録して継続する。
            _logger.LogDebug(ex, ".lnk を開けませんでした: {Path}", file.FullName);
            return new ShortcutReadResult(null, file.FullName, ShellLinkReadError.Truncated);
        }
    }

    /// <summary>再試行の間隔。</summary>
    public static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>再試行の最大回数。</summary>
    public const int MaxReadAttempts = 3;

    /// <summary>
    /// 1 件を読み取る。失敗したら <see cref="RetryInterval"/> 間隔で
    /// 最大 <see cref="MaxReadAttempts"/> 回まで再試行する。
    /// </summary>
    /// <remarks>
    /// 監視イベントで呼ばれる経路のための多重定義。書き込み途中のファイルを読んで
    /// 失敗した場合に効く。3 回失敗したらスキップしてログへ記録する。
    /// </remarks>
    public async Task<ShortcutReadResult> ReadWithRetryAsync(
        string shortcutPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(shortcutPath);

        var result = default(ShortcutReadResult)!;
        for (var attempt = 1; attempt <= MaxReadAttempts; attempt++)
        {
            result = Read(new FileInfo(shortcutPath));
            if (result.IsSuccess)
            {
                return result;
            }

            if (attempt < MaxReadAttempts)
            {
                await Task.Delay(RetryInterval, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }

        _logger.LogInformation(
            "{Attempts} 回試しても読み取れませんでした。スキップします: {Path}", MaxReadAttempts, shortcutPath);

        return result;
    }

    /// <summary>
    /// 他プロセスが更新中でも読めるように共有指定して開く。
    /// </summary>
    private static byte[] ReadAllBytesShared(string path)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);

        var length = (int)Math.Min(stream.Length, int.MaxValue);
        var buffer = new byte[length];
        stream.ReadExactly(buffer, 0, length);

        return buffer;
    }
}
