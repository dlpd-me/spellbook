using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace Spellbook.Data;

/// <summary>
/// 書き込みの直列化キュー。
/// </summary>
/// <remarks>
/// <para>
/// 同期（全件走査・監視）、CSV インポート、<c>link_state</c> の更新を**すべて同じキューに載せる**。
/// 書き込み側のコネクションは常に 1 本に保たれ、書き込みどうしの同時実行が起きない。
/// 読み取り（検索）は別コネクションで行うため、WAL によりブロックされない。
/// </para>
/// <para>
/// 読み取り専用モードでは、そもそもこのキューへ何も載せない。
/// </para>
/// </remarks>
public sealed class WriteQueue : IAsyncDisposable
{
    private readonly SqliteConnectionFactory _factory;
    private readonly Channel<WorkItem> _channel;
    private readonly Task _worker;
    private readonly CancellationTokenSource _shutdown = new();

    public WriteQueue(SqliteConnectionFactory factory)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _channel = Channel.CreateUnbounded<WorkItem>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });

        _worker = Task.Run(RunAsync);
    }

    private sealed record WorkItem(
        Func<SqliteConnection, CancellationToken, object?> Work,
        TaskCompletionSource<object?>? Completion,
        CancellationToken CancellationToken);

    /// <summary>結果を待つ書き込みを登録する。</summary>
    public async Task<T> EnqueueAsync<T>(
        Func<SqliteConnection, CancellationToken, T> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var item = new WorkItem((c, ct) => work(c, ct), completion, cancellationToken);

        if (!_channel.Writer.TryWrite(item))
        {
            throw new RepositoryException("書き込みキューが既に閉じられています。");
        }

        return (T)(await completion.Task.ConfigureAwait(false))!;
    }

    /// <summary>
    /// 結果を待たない書き込みを登録する（<c>link_state</c> の更新など）。
    /// </summary>
    /// <remarks>失敗しても呼び出し元の操作は成功として扱う。例外はキュー内で握りつぶす。</remarks>
    public void EnqueueFireAndForget(Action<SqliteConnection> work)
    {
        ArgumentNullException.ThrowIfNull(work);

        _channel.Writer.TryWrite(new WorkItem(
            (c, _) =>
            {
                work(c);
                return null;
            },
            Completion: null,
            CancellationToken.None));
    }

    /// <summary>
    /// 受け付けを止め、残っている書き込みの完了を待つ。
    /// </summary>
    /// <returns>時間内に完了したか。</returns>
    public async Task<bool> DrainAsync(TimeSpan timeout)
    {
        _channel.Writer.TryComplete();

        var completed = await Task.WhenAny(_worker, Task.Delay(timeout)).ConfigureAwait(false);
        return completed == _worker;
    }

    private async Task RunAsync()
    {
        // 書き込み側コネクションは 1 本だけ。ワーカーの生存期間そのまま持ち続ける。
        SqliteConnection? connection = null;
        try
        {
            await foreach (var item in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                if (item.Completion is not null && item.CancellationToken.IsCancellationRequested)
                {
                    item.Completion.TrySetCanceled(item.CancellationToken);
                    continue;
                }

                try
                {
                    connection ??= _factory.CreateAndOpen();
                    var result = item.Work(connection, item.CancellationToken);
                    item.Completion?.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    // 結果を待たない書き込みの失敗は、呼び出し元へ伝える相手がいない。
                    // ここで握りつぶし、キュー自体は動かし続ける。
                    item.Completion?.TrySetException(ex);
                }
            }
        }
        finally
        {
            connection?.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _channel.Writer.TryComplete();

        try
        {
            await _worker.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 終了時のキャンセルは想定内。
        }

        _shutdown.Dispose();
    }
}
