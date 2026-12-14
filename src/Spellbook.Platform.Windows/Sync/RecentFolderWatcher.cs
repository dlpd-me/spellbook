using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Spellbook.Platform.Windows.Sync;

/// <summary>
/// Recent フォルダの追加・更新を監視する。
/// </summary>
/// <remarks>
/// <para>
/// **<c>Filter</c> を指定しない。** フィルタはファイル名に対して働くため、Explorer が
/// 一時ファイル名で書いてから <c>.lnk</c> へリネームする経路では <c>Created</c> も
/// <c>Renamed</c> も落ちて届かない。全ファイルのイベントを受け、ハンドラ内で
/// <c>Path.GetExtension</c> を <c>OrdinalIgnoreCase</c> で判定する。
/// </para>
/// <para>
/// 同一パスの連続イベントは <see cref="CoalesceWindow"/> でまとめる。
/// 書き込み中のファイルを読んで失敗するのを避けるため。
/// </para>
/// <para>
/// <c>Deleted</c> では何もしない。ショートカットが削除されても DB レコードは削除しない（要件）。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class RecentFolderWatcher : IDisposable
{
    /// <summary>同一パスの連続イベントをまとめる窓。</summary>
    public static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(500);

    /// <summary>まとめた結果を流し込む間隔。</summary>
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>バッファ。溢れると <c>Error</c> が飛ぶ。</summary>
    private const int InternalBufferSize = 64 * 1024;

    private readonly string _folderPath;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _pending =
        new(StringComparer.OrdinalIgnoreCase);

    private FileSystemWatcher? _watcher;
    private ITimer? _flushTimer;
    private bool _disposed;

    public RecentFolderWatcher(
        string folderPath,
        TimeProvider? timeProvider = null,
        ILogger<RecentFolderWatcher>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);

        _folderPath = folderPath;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<RecentFolderWatcher>.Instance;
    }

    /// <summary>まとめ終えたショートカットのパスを通知する。</summary>
    public event Action<string>? ShortcutChanged;

    /// <summary>
    /// 監視が失敗した（<c>InternalBufferOverflowException</c> を含む）。
    /// 受け取った側は全件走査でのリカバリを検討する。
    /// </summary>
    public event Action<Exception>? Failed;

    public bool IsWatching => _watcher?.EnableRaisingEvents ?? false;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_watcher is not null)
        {
            return;
        }

        var watcher = new FileSystemWatcher(_folderPath)
        {
            // Filter は指定しない。
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName
                | NotifyFilters.LastWrite
                | NotifyFilters.CreationTime
                | NotifyFilters.Size,
            InternalBufferSize = InternalBufferSize,
        };

        watcher.Created += OnChanged;
        watcher.Changed += OnChanged;
        watcher.Renamed += OnRenamed;
        watcher.Error += OnError;

        // Deleted は購読しない。レコードを削除しないため、検知する意味がない。
        watcher.EnableRaisingEvents = true;

        _watcher = watcher;
        _flushTimer = _timeProvider.CreateTimer(_ => Flush(), null, FlushInterval, FlushInterval);
    }

    public void Stop()
    {
        _flushTimer?.Dispose();
        _flushTimer = null;

        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Created -= OnChanged;
            _watcher.Changed -= OnChanged;
            _watcher.Renamed -= OnRenamed;
            _watcher.Error -= OnError;
            _watcher.Dispose();
            _watcher = null;
        }

        _pending.Clear();
    }

    private void OnChanged(object sender, FileSystemEventArgs e) => Enqueue(e.FullPath);

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        // 新しい名前が .lnk なら再読込。旧名に対する DB 操作はしない。
        Enqueue(e.FullPath);
    }

    private void OnError(object sender, ErrorEventArgs e)
    {
        var exception = e.GetException();
        _logger.LogWarning(exception, "Recent フォルダの監視でエラーが発生しました。");
        Failed?.Invoke(exception);
    }

    private void Enqueue(string fullPath)
    {
        if (!RecentFolderScanner.IsShortcut(fullPath))
        {
            return;
        }

        _pending[fullPath] = _timeProvider.GetUtcNow();
    }

    /// <summary>まとめ窓を過ぎたものを通知する。</summary>
    private void Flush()
    {
        var now = _timeProvider.GetUtcNow();

        foreach (var (path, lastEvent) in _pending)
        {
            if (now - lastEvent < CoalesceWindow)
            {
                continue;
            }

            // 取り出せた場合だけ通知する。取り出しと追加が競合しても二重通知にならない。
            if (_pending.TryRemove(new KeyValuePair<string, DateTimeOffset>(path, lastEvent)))
            {
                try
                {
                    ShortcutChanged?.Invoke(path);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "監視イベントの処理で例外が発生しました: {Path}", path);
                }
            }
        }
    }

    /// <summary>
    /// テスト用。まだ通知していない（まとめ窓の中にいる）パス。
    /// </summary>
    /// <remarks>
    /// 監視イベントは OS から非同期に届くため、テストは「届いたか」を待つ必要がある。
    /// 実時間の待ちで代用すると、テストプロジェクトの並行実行で CPU を奪われたときに
    /// 判定が変わる。届いたかどうかはここで直接見る。
    /// </remarks>
    internal IReadOnlyCollection<string> PendingPathsForTesting => [.. _pending.Keys];

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }
}
