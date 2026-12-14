using System.Globalization;
using System.Text;
using System.Threading.Channels;

namespace Spellbook.Platform.Windows.Logging;

/// <summary>
/// ログをファイルへ書き出す。
/// </summary>
/// <remarks>
/// <para>
/// **書き込みは非同期キューで直列化する。** 複数スレッドから同時に来ても順序が乱れず、
/// 呼び出し元がディスク待ちでブロックしない。
/// </para>
/// <para>
/// 日付ごとに新しいファイルへ切り替え、1 ファイルが上限を超えたら <c>-1</c>、<c>-2</c> の連番へ移す。
/// </para>
/// </remarks>
public sealed class FileLogWriter : IAsyncDisposable
{
    private readonly FileLoggerOptions _options;
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    private readonly Task _worker;

    private string? _currentPath;
    private DateOnly _currentDate;
    private int _sequence;
    private int _pending;
    private bool _disposed;

    public FileLogWriter(FileLoggerOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        Directory.CreateDirectory(_options.Directory);

        _worker = Task.Run(RunAsync);
    }

    /// <summary>1 行を書き込みキューへ積む。呼び出し元は待たない。</summary>
    public void Write(string line)
    {
        if (_disposed)
        {
            return;
        }

        Interlocked.Increment(ref _pending);
        if (!_queue.Writer.TryWrite(line))
        {
            Interlocked.Decrement(ref _pending);
        }
    }

    /// <summary>
    /// 受け付けを止め、書き込みの完了を待つ。**終了時に 1 回だけ呼ぶ。**
    /// </summary>
    /// <remarks>
    /// これを呼んだ後の <see cref="Write"/> は捨てられる。途中経過を待ちたいだけなら
    /// <see cref="WaitForIdleAsync"/> を使う。
    /// </remarks>
    public async Task FlushAsync(TimeSpan timeout)
    {
        _queue.Writer.TryComplete();
        await Task.WhenAny(_worker, Task.Delay(timeout)).ConfigureAwait(false);
    }

    /// <summary>
    /// 書き残しが無くなるまで待つ。受け付けは止めない。
    /// </summary>
    /// <remarks>
    /// <c>ChannelReader.Count</c> はこのチャネル構成では使えないため、自前で数える。
    /// </remarks>
    public async Task WaitForIdleAsync(TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;

        while (Volatile.Read(ref _pending) > 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(5).ConfigureAwait(false);
        }
    }

    /// <summary>その日のログファイルのパス。</summary>
    public static string BuildFileName(DateOnly date, int sequence) =>
        sequence == 0
            ? $"spellbook-{date:yyyyMMdd}.log"
            : $"spellbook-{date:yyyyMMdd}-{sequence}.log";

    /// <summary>
    /// 保持日数を超えた古いファイルを削除する。起動時に 1 回だけ呼ぶ。
    /// </summary>
    /// <returns>削除した件数。</returns>
    public static int PruneOldFiles(string directory, int retentionDays, DateOnly today)
    {
        // 0 は「削除しない」。
        if (retentionDays <= 0)
        {
            return 0;
        }

        var threshold = today.AddDays(-retentionDays);
        var deleted = 0;

        foreach (var path in SafeEnumerate(directory))
        {
            if (!TryParseDate(Path.GetFileName(path), out var date) || date >= threshold)
            {
                continue;
            }

            try
            {
                File.Delete(path);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 使用中などで消せなくても、次回の起動で消せればよい。
            }
        }

        return deleted;
    }

    private static IEnumerable<string> SafeEnumerate(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "spellbook-*.log");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>ファイル名から日付を取り出す。<c>spellbook-yyyyMMdd[-n].log</c>。</summary>
    internal static bool TryParseDate(string fileName, out DateOnly date)
    {
        date = default;

        const string prefix = "spellbook-";
        if (!fileName.StartsWith(prefix, StringComparison.Ordinal) || fileName.Length < prefix.Length + 8)
        {
            return false;
        }

        return DateOnly.TryParseExact(
            fileName.AsSpan(prefix.Length, 8),
            "yyyyMMdd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);
    }

    private async Task RunAsync()
    {
        var buffer = new StringBuilder();

        await foreach (var line in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            buffer.Clear();
            buffer.AppendLine(line);
            var count = 1;

            // 溜まっている分をまとめて書く。1 行ごとに開き直すより速い。
            while (_queue.Reader.TryRead(out var more))
            {
                buffer.AppendLine(more);
                count++;
            }

            TryAppend(buffer.ToString());
            Interlocked.Add(ref _pending, -count);
        }
    }

    private void TryAppend(string text)
    {
        try
        {
            File.AppendAllText(ResolvePath(text.Length), text, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // ログの書き込み失敗でアプリを止めない。報告先も無いので黙って捨てる。
        }
    }

    /// <summary>書き込み先を決める。日付が変わったか上限を超えたら切り替える。</summary>
    private string ResolvePath(int pendingBytes)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);

        if (_currentPath is null || today != _currentDate)
        {
            _currentDate = today;
            _sequence = 0;
            _currentPath = Path.Combine(_options.Directory, BuildFileName(today, _sequence));
            return _currentPath;
        }

        try
        {
            var info = new FileInfo(_currentPath);
            if (info.Exists && info.Length + pendingBytes > _options.MaxFileSizeBytes)
            {
                _sequence++;
                _currentPath = Path.Combine(_options.Directory, BuildFileName(today, _sequence));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return _currentPath;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await FlushAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
    }
}
