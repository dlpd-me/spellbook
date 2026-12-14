namespace Spellbook.Tests.Shared;

/// <summary>
/// 手で進めるテスト用の時計。
/// </summary>
/// <remarks>
/// <para>
/// テストプロジェクトどうしを参照させないため、ソースだけを各プロジェクトへ取り込む
/// （<c>Spellbook.Core.Tests</c> の <c>ShellLinkBinaryBuilder</c> と同じやり方）。
/// </para>
/// <para>
/// 実時間の <c>Task.Delay</c> で「窓が過ぎたはず」と期待するテストは、<c>dotnet test</c> が
/// テストプロジェクトをプロセスごと並行実行したときに CPU を奪われて落ちる。
/// 時間で決まる振る舞いの判定にはこの時計を使い、経過は <see cref="Advance"/> でだけ作る。
/// </para>
/// <para>
/// この時計で作ったタイマーは <see cref="Advance"/> の中で満期を迎えた順に発火する。
/// 発火はロックの外で、<see cref="Advance"/> を呼んだスレッドから同期的に行う。
/// 時計は満期の時刻まで進めてからコールバックを呼ぶため、コールバックが見る
/// <see cref="GetUtcNow"/> は満期の時刻になる。
/// </para>
/// </remarks>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<ManualTimer> _timers = [];

    private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _utcNow;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var timer = new ManualTimer(this, callback, state);

        lock (_gate)
        {
            _timers.Add(timer);
        }

        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>時計を進める。途中で満期を迎えたタイマーを時刻順に発火する。</summary>
    public void Advance(TimeSpan amount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(amount, TimeSpan.Zero);

        DateTimeOffset target;
        lock (_gate)
        {
            target = _utcNow + amount;
        }

        while (true)
        {
            ManualTimer? next = null;

            lock (_gate)
            {
                foreach (var timer in _timers)
                {
                    if (timer.DueAt is { } dueAt && dueAt <= target && (next is null || dueAt < next.DueAt))
                    {
                        next = timer;
                    }
                }

                if (next is null)
                {
                    _utcNow = target;
                    return;
                }

                _utcNow = next.DueAt!.Value;
            }

            next.Fire();
        }
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period = Timeout.InfiniteTimeSpan;
        private bool _disposed;

        /// <summary>次の満期。<c>null</c> なら停止中。</summary>
        public DateTimeOffset? DueAt { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                _period = period;
                DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : owner._utcNow + dueTime;
            }

            return true;
        }

        /// <summary>満期の処理。周期が正のときだけ次回を仕込む（0 以下は 1 回限り）。</summary>
        public void Fire()
        {
            lock (owner._gate)
            {
                DueAt = _period > TimeSpan.Zero ? owner._utcNow + _period : null;
            }

            callback(state);
        }

        public void Dispose()
        {
            lock (owner._gate)
            {
                _disposed = true;
                DueAt = null;
                owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
