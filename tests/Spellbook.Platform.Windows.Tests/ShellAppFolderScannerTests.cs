using Spellbook.Platform.Windows.Apps;
using Spellbook.Platform.Windows.Interop;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>AppsFolder の列挙の終わり方のテスト。</summary>
/// <remarks>
/// 途中までの一覧を成功として返すと、同期が残りのアプリを消してしまう。
/// 失敗とキャンセルを、正常な終わりと取り違えないことを見る。
/// </remarks>
public sealed class ShellAppFolderScannerTests
{
    private const int S_OK = 0;
    private const int S_FALSE = 1;
    private const int E_FAIL = unchecked((int)0x80004005);

    [Fact]
    public void CollectItems_StopsAtTheEnd()
    {
        var items = new List<nint>();

        ShellAppFolderScanner.CollectItems(
            new FakeEnumerator(_ => S_OK, count: 3), items, p => p, CancellationToken.None);

        Assert.Equal([1, 2, 3], items);
    }

    [Fact]
    public void CollectItems_ThrowsWhenItFailsPartway()
    {
        var items = new List<nint>();
        var enumerator = new FakeEnumerator(call => call == 3 ? E_FAIL : S_OK, count: 5);

        Assert.Throws<InvalidOperationException>(
            () => ShellAppFolderScanner.CollectItems(enumerator, items, p => p, CancellationToken.None));

        // 受け取った分は呼び出し側に渡っていて、解放できる。
        Assert.Equal([1, 2], items);
    }

    [Fact]
    public void CollectItems_HandsOverEveryPointerWhenCancelled()
    {
        // 2 件目を返している最中にキャンセルされても、その 1 件を取りこぼさない。
        using var cancellation = new CancellationTokenSource();
        var items = new List<nint>();
        var enumerator = new FakeEnumerator(
            call =>
            {
                if (call == 2)
                {
                    cancellation.Cancel();
                }

                return S_OK;
            },
            count: 5);

        Assert.Throws<OperationCanceledException>(
            () => ShellAppFolderScanner.CollectItems(enumerator, items, p => p, cancellation.Token));

        Assert.Equal(2, enumerator.Calls);
        Assert.Equal([1, 2], items);
    }

    [Fact]
    public async Task ScanAsync_ReportsFailureWhenTheEnumerationFailsPartway()
    {
        // 本物の列挙子から 2 件受け取った後で失敗させる。
        var scanner = new ShellAppFolderScanner(
            () => new FailingEnumerator(ShellAppFolderScanner.OpenAppsFolder(), failAt: 3));

        var result = await scanner.ScanAsync();

        Assert.False(result.Succeeded);
        Assert.Empty(result.Entries);
        Assert.NotNull(result.FailureReason);
    }

    /// <summary>1 から始まる連番をポインタの代わりに返す。</summary>
    private sealed class FakeEnumerator(Func<int, int> result, int count) : IEnumShellItems
    {
        public int Calls { get; private set; }

        public int Next(uint requested, out nint item, out uint fetched)
        {
            Calls++;
            var hresult = Calls > count ? S_FALSE : result(Calls);
            item = hresult == S_OK ? Calls : 0;
            fetched = hresult == S_OK ? 1u : 0u;
            return hresult;
        }

        public int Skip(uint requested) => throw new NotSupportedException();

        public int Reset() => throw new NotSupportedException();

        public int Clone(out nint enumerator) => throw new NotSupportedException();
    }

    private sealed class FailingEnumerator(IEnumShellItems inner, int failAt) : IEnumShellItems
    {
        private int _calls;

        public int Next(uint requested, out nint item, out uint fetched)
        {
            if (++_calls < failAt && inner.Next(requested, out item, out fetched) == S_OK)
            {
                return S_OK;
            }

            item = 0;
            fetched = 0;
            return E_FAIL;
        }

        public int Skip(uint requested) => throw new NotSupportedException();

        public int Reset() => throw new NotSupportedException();

        public int Clone(out nint enumerator) => throw new NotSupportedException();
    }
}
