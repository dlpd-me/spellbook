using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>多重起動制御のテスト。</summary>
public sealed class SingleInstanceGuardTests
{
    private static (string MutexName, string PipeName) UniqueNames()
    {
        var id = Guid.NewGuid().ToString("N");
        return ($@"Local\SpellbookTests.{id}", $"SpellbookTests.Activate.{id}");
    }

    /// <summary>
    /// 別スレッドで排他を試みる。
    /// </summary>
    /// <remarks>
    /// Win32 のミューテックスは**所有権がスレッド単位**で、既に所有しているスレッドからの
    /// 取得は再入として成功する。実際の 2 つ目のインスタンスは別プロセス（＝別スレッド）
    /// なので、その状況を再現するために呼び出しスレッドを分ける。
    /// </remarks>
    private static SingleInstanceStatus AcquireOnAnotherThread(SingleInstanceGuard guard)
    {
        var status = default(SingleInstanceStatus);
        var thread = new Thread(() => status = guard.TryAcquire());
        thread.Start();
        thread.Join();

        return status;
    }

    [Fact]
    public void FirstInstance_BecomesPrimary()
    {
        var (mutexName, pipeName) = UniqueNames();
        using var guard = new SingleInstanceGuard(mutexName, pipeName);

        Assert.Equal(SingleInstanceStatus.Primary, guard.TryAcquire());
    }

    [Fact]
    public void SecondInstance_SeesAlreadyRunning()
    {
        var (mutexName, pipeName) = UniqueNames();

        using var first = new SingleInstanceGuard(mutexName, pipeName);
        Assert.Equal(SingleInstanceStatus.Primary, first.TryAcquire());

        using var second = new SingleInstanceGuard(mutexName, pipeName);
        Assert.Equal(SingleInstanceStatus.AlreadyRunning, AcquireOnAnotherThread(second));
    }

    [Fact]
    public void ReleasedMutex_CanBeAcquiredAgain()
    {
        var (mutexName, pipeName) = UniqueNames();

        var first = new SingleInstanceGuard(mutexName, pipeName);
        Assert.Equal(SingleInstanceStatus.Primary, first.TryAcquire());
        first.Dispose();

        using var second = new SingleInstanceGuard(mutexName, pipeName);
        Assert.Equal(SingleInstanceStatus.Primary, second.TryAcquire());
    }

    [Fact]
    public async Task ActivationRequest_ReachesThePrimaryInstance()
    {
        var (mutexName, pipeName) = UniqueNames();

        using var primary = new SingleInstanceGuard(mutexName, pipeName);
        primary.TryAcquire();

        var activated = new TaskCompletionSource();
        primary.ActivationRequested += () => activated.TrySetResult();
        primary.StartListening();

        using var second = new SingleInstanceGuard(mutexName, pipeName);
        Assert.Equal(SingleInstanceStatus.AlreadyRunning, AcquireOnAnotherThread(second));
        Assert.True(second.RequestActivation());

        await activated.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task MultipleActivationRequests_AreAllReceived()
    {
        var (mutexName, pipeName) = UniqueNames();

        using var primary = new SingleInstanceGuard(mutexName, pipeName);
        primary.TryAcquire();

        var received = 0;
        var allReceived = new TaskCompletionSource();
        primary.ActivationRequested += () =>
        {
            if (Interlocked.Increment(ref received) == 3)
            {
                allReceived.TrySetResult();
            }
        };
        primary.StartListening();

        for (var i = 0; i < 3; i++)
        {
            using var other = new SingleInstanceGuard(mutexName, pipeName);
            Assert.Equal(SingleInstanceStatus.AlreadyRunning, AcquireOnAnotherThread(other));
            Assert.True(other.RequestActivation());
        }

        await allReceived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(3, received);
    }

    [Fact]
    public void RequestActivation_WithoutServerTimesOutQuietly()
    {
        // パイプサーバが立つ前に来た場合は 2 秒で諦めて黙って終了する。
        var (mutexName, pipeName) = UniqueNames();
        using var guard = new SingleInstanceGuard(mutexName, pipeName);

        var started = DateTimeOffset.UtcNow;
        var sent = guard.RequestActivation();
        var elapsed = DateTimeOffset.UtcNow - started;

        Assert.False(sent);

        // 2 秒のタイムアウトを大きく超えないこと。
        Assert.True(elapsed < TimeSpan.FromSeconds(6), $"{elapsed.TotalSeconds:F1} 秒かかった");
    }

    [Fact]
    public void DefaultNames_MatchTheDesign()
    {
        Assert.Equal(@"Local\Spellbook.SingleInstance", SingleInstanceGuard.MutexName);
        Assert.Equal("show", SingleInstanceGuard.ShowCommand);
        Assert.Equal(TimeSpan.FromSeconds(2), SingleInstanceGuard.SendTimeout);
        Assert.StartsWith("Spellbook.Activate.", SingleInstanceGuard.BuildDefaultPipeName(), StringComparison.Ordinal);
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        var (mutexName, pipeName) = UniqueNames();
        var guard = new SingleInstanceGuard(mutexName, pipeName);
        guard.TryAcquire();
        guard.StartListening();

        guard.Dispose();
        guard.Dispose();
    }
}
