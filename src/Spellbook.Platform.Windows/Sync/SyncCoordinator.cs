using System.Runtime.Versioning;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Core.Domain;
using Spellbook.Core.Repositories;

namespace Spellbook.Platform.Windows.Sync;

/// <summary>全件走査の契機。</summary>
public enum FullScanTrigger
{
    Startup,
    WatcherError,
    WatcherRecreated,
    PowerResume,
    SessionUnlock,
}

/// <summary>
/// 走査・監視の統括と DB への反映。
/// </summary>
/// <remarks>
/// <para>
/// 起動時に全件走査してから監視を始める。走査中も検索はできる（読み取りは別コネクション）。
/// </para>
/// <para>
/// **削除されたショートカットのレコードは消さない。** そもそも DB 側の全件突き合わせを行わない。
/// </para>
/// <para>
/// 読み取り専用モードでは走査も監視も行わない。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class SyncCoordinator : IAsyncDisposable
{
    /// <summary>リカバリのクールダウン。直前の全件走査から 30 秒以内なら見送る。</summary>
    public static readonly TimeSpan RecoveryCooldown = TimeSpan.FromSeconds(30);

    /// <summary>ウォッチャ再作成の間隔。最後の値で上限なく繰り返す。</summary>
    public static readonly TimeSpan[] WatcherRetryDelays =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(60),
    ];

    private readonly RecentFolderScanner _scanner;
    private readonly RecentFolderWatcher _watcher;
    private readonly IRecentEntryRepository _repository;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly bool _readOnly;

    // 走査と監視イベントの処理を同時実行 1 の直列キューに載せる。
    private readonly Channel<Func<CancellationToken, Task>> _work =
        Channel.CreateUnbounded<Func<CancellationToken, Task>>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });

    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _worker;

    private DateTimeOffset _lastFullScanAt = DateTimeOffset.MinValue;
    private bool _disposed;

    public SyncCoordinator(
        RecentFolderScanner scanner,
        RecentFolderWatcher watcher,
        IRecentEntryRepository repository,
        bool readOnly = false,
        TimeProvider? timeProvider = null,
        ILogger<SyncCoordinator>? logger = null)
    {
        _scanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
        _watcher = watcher ?? throw new ArgumentNullException(nameof(watcher));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _readOnly = readOnly;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<SyncCoordinator>.Instance;

        _worker = Task.Run(RunAsync);
    }

    /// <summary>読み取り専用モードか。</summary>
    public bool IsReadOnly => _readOnly;

    /// <summary>
    /// Recent フォルダを監視しているか。
    /// </summary>
    /// <remarks>
    /// 起動ログへ出して「常駐しているのに反映されない」を切り分けられるようにする。
    /// </remarks>
    public bool IsWatching => _watcher.IsWatching;

    /// <summary>これまでに実行した全件走査の回数。</summary>
    public int FullScanCount { get; private set; }

    /// <summary>直前の全件走査で反映した件数。</summary>
    public int LastFullScanEntryCount { get; private set; }

    /// <summary>全件走査が終わった。</summary>
    public event Action<FullScanTrigger, int>? FullScanCompleted;

    /// <summary>
    /// DB へ反映した（全件走査・単発の両方）。
    /// </summary>
    /// <remarks>
    /// 表示用の先読みをやり直す契機。**同期のワーカースレッドから発火する。**
    /// 受け取った側で UI スレッドへ渡すこと。
    /// </remarks>
    public event Action? EntriesChanged;

    /// <summary>
    /// 起動時の処理。全件走査してから監視を始める。
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_readOnly)
        {
            // 走査も監視も行わない。検索と「開く」とエクスポートのみ動く。
            _logger.LogInformation("読み取り専用モードのため、走査と監視を開始しません。");
            return;
        }

        _watcher.ShortcutChanged += OnShortcutChanged;
        _watcher.Failed += OnWatcherFailed;

        await RequestFullScanAsync(FullScanTrigger.Startup, force: true, cancellationToken).ConfigureAwait(false);

        if (!TryStartWatcher())
        {
            // 監視の開始に失敗しても全件走査の結果は使える。検索は継続する。
            // 背後で再作成を試み続ける。
            _ = RetryWatcherAsync(_shutdown.Token);
        }
    }

    private bool TryStartWatcher()
    {
        try
        {
            _watcher.Start();
            return _watcher.IsWatching;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _logger.LogWarning(ex, "監視を開始できませんでした。");
            return false;
        }
    }

    /// <summary>
    /// ウォッチャの再作成を 5 秒 → 15 秒 → 60 秒の間隔で試みる。
    /// </summary>
    /// <remarks>
    /// 60 秒間隔での試行は上限なく継続する。再作成に成功したら、停止中の変更を
    /// 取りこぼしているため全件走査でやり直す。
    /// </remarks>
    private async Task RetryWatcherAsync(CancellationToken cancellationToken)
    {
        var attempt = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            var delay = WatcherRetryDelays[Math.Min(attempt, WatcherRetryDelays.Length - 1)];
            attempt++;

            try
            {
                await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            _watcher.Stop();
            if (!TryStartWatcher())
            {
                continue;
            }

            _logger.LogInformation("監視を再開しました（{Attempt} 回目）。", attempt);

            // 停止中の変更を取りこぼしているため全件走査でやり直す。
            await RequestFullScanAsync(FullScanTrigger.WatcherRecreated, force: false, cancellationToken)
                .ConfigureAwait(false);

            return;
        }
    }

    /// <summary>
    /// 全件走査を要求する。クールダウン中は見送る。
    /// </summary>
    /// <param name="force">クールダウンを無視する。起動時に使う。</param>
    /// <returns>実行したか。</returns>
    /// <remarks>
    /// **全件走査を要求する経路はこれ 1 つに保つ。** 契機ごとの薄いラッパーを生やさない。
    /// 以前は <c>OnPowerResumeAsync</c> / <c>OnSessionUnlockAsync</c> があったが、
    /// **どこからも呼ばれていないことに気づけないまま残っていた**（スリープ復帰・
    /// ロック解除のリカバリが丸ごと動いていなかった）。契機は <see cref="FullScanTrigger"/> で表す。
    /// </remarks>
    public async Task<bool> RequestFullScanAsync(
        FullScanTrigger trigger,
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        if (_readOnly)
        {
            return false;
        }

        if (!force && !IsCooldownElapsed())
        {
            _logger.LogDebug("直前の全件走査から {Seconds} 秒以内のため見送ります（{Trigger}）。",
                RecoveryCooldown.TotalSeconds, trigger);
            return false;
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        await _work.Writer.WriteAsync(
            async token =>
            {
                try
                {
                    await RunFullScanAsync(trigger, token).ConfigureAwait(false);
                    completion.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
            },
            cancellationToken).ConfigureAwait(false);

        return await completion.Task.ConfigureAwait(false);
    }

    /// <summary>クールダウンを過ぎているか。</summary>
    public bool IsCooldownElapsed() =>
        _timeProvider.GetUtcNow() - _lastFullScanAt >= RecoveryCooldown;

    private async Task RunFullScanAsync(FullScanTrigger trigger, CancellationToken cancellationToken)
    {
        _logger.LogInformation("全件走査を開始します（{Trigger}）。", trigger);

        var entries = await _scanner.ScanEntriesAsync(cancellationToken).ConfigureAwait(false);

        // 500 件ごとのコミットはリポジトリ側で行う。
        // DB にあって Recent フォルダに無いレコードは触らない。突き合わせ自体を行わない。
        await _repository.UpsertAsync(entries, cancellationToken).ConfigureAwait(false);

        _lastFullScanAt = _timeProvider.GetUtcNow();
        FullScanCount++;
        LastFullScanEntryCount = entries.Count;

        _logger.LogInformation("全件走査が完了しました（{Count} 件）。", entries.Count);
        FullScanCompleted?.Invoke(trigger, entries.Count);

        if (entries.Count > 0)
        {
            EntriesChanged?.Invoke();
        }
    }

    private void OnShortcutChanged(string shortcutPath)
    {
        if (_readOnly)
        {
            return;
        }

        _work.Writer.TryWrite(async token =>
        {
            var result = await _scanner.ReadWithRetryAsync(shortcutPath, token).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                // 読み取り不可の 1 件は DB を変更しない。
                return;
            }

            await _repository.UpsertAsync([result.Entry!], token).ConfigureAwait(false);

            // 表示用の先読みをやり直させる。ここが常駐中の主な更新経路。
            EntriesChanged?.Invoke();
        });
    }

    private void OnWatcherFailed(Exception exception)
    {
        // イベントの取りこぼしが確実に発生しているため全件走査でやり直す。
        _ = RequestFullScanAsync(FullScanTrigger.WatcherError);

        // ウォッチャ自体が死んでいる場合は再作成を試みる。
        // バッファ溢れのように監視が生きたままのこともあるため、状態を見てから判断する。
        if (!_watcher.IsWatching)
        {
            _ = RetryWatcherAsync(_shutdown.Token);
        }
    }

    private async Task RunAsync()
    {
        try
        {
            await foreach (var work in _work.Reader.ReadAllAsync(_shutdown.Token).ConfigureAwait(false))
            {
                try
                {
                    await work(_shutdown.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // 1 件の失敗で同期全体を止めない。
                    _logger.LogWarning(ex, "同期処理で例外が発生しました。");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _watcher.ShortcutChanged -= OnShortcutChanged;
        _watcher.Failed -= OnWatcherFailed;
        _watcher.Stop();

        _work.Writer.TryComplete();

        // 進行中の書き込みの完了を待つ。
        await Task.WhenAny(_worker, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);

        await _shutdown.CancelAsync().ConfigureAwait(false);
        _shutdown.Dispose();
    }
}
