using System.Globalization;
using System.IO.Pipes;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Platform.Windows.Interop;

namespace Spellbook.Platform.Windows;

/// <summary>起動の判定結果。</summary>
public enum SingleInstanceStatus
{
    /// <summary>このプロセスが 1 つ目。常駐を開始してよい。</summary>
    Primary,

    /// <summary>既に常駐しているプロセスがある。自プロセスは即座に終了する。</summary>
    AlreadyRunning,
}

/// <summary>
/// 多重起動制御と既存インスタンスへの表示要求。
/// </summary>
/// <remarks>
/// <para>
/// 名前付きミューテックスで排他し、2 つ目のインスタンスは名前付きパイプで
/// 1 つ目へ <c>show</c> を送ってから終了する。
/// </para>
/// <para>
/// <c>Local\</c> を使うのは、複数ユーザーが同時ログオンしている環境で互いの起動を妨げないため。
/// 異常終了してもミューテックスは OS が解放するため、残留による起動不能は発生しない。
/// </para>
/// <para>
/// **前面化の権利は 2 つ目のプロセスが譲る。** <c>AllowSetForegroundWindow</c> は
/// 呼び出し元の権利を相手へ渡す API で、自分で自分に呼んでも意味がない。
/// そのため、まずパイプのハンドシェイクで既存プロセスの PID を受け取る。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class SingleInstanceGuard : IDisposable
{
    public const string MutexName = @"Local\Spellbook.SingleInstance";

    /// <summary>表示要求のコマンド文字列。</summary>
    public const string ShowCommand = "show";

    /// <summary>送信のタイムアウト。</summary>
    public static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(2);

    private readonly string _mutexName;
    private readonly string _pipeName;
    private readonly ILogger _logger;

    private readonly TaskCompletionSource _listening =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Mutex? _mutex;
    private CancellationTokenSource? _serverShutdown;
    private Task? _serverTask;
    private bool _disposed;

    /// <param name="mutexName">排他に使う名前。テストのため差し替え可能にしている。</param>
    /// <param name="pipeName">パイプ名。既定はセッション ID を含む。</param>
    public SingleInstanceGuard(
        string? mutexName = null,
        string? pipeName = null,
        ILogger<SingleInstanceGuard>? logger = null)
    {
        _mutexName = mutexName ?? MutexName;
        _pipeName = pipeName ?? BuildDefaultPipeName();
        _logger = logger ?? NullLogger<SingleInstanceGuard>.Instance;
    }

    /// <summary>既定のパイプ名 <c>Spellbook.Activate.{セッション ID}</c>。</summary>
    public static string BuildDefaultPipeName() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"Spellbook.Activate.{System.Diagnostics.Process.GetCurrentProcess().SessionId}");

    /// <summary>既存インスタンスから表示要求が届いた。</summary>
    public event Action? ActivationRequested;

    /// <summary>排他を取得する。</summary>
    public SingleInstanceStatus TryAcquire()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _mutex = new Mutex(initiallyOwned: false, _mutexName, out _);

        try
        {
            // 待たない。取れなければ既に常駐している。
            if (!_mutex.WaitOne(TimeSpan.Zero, exitContext: false))
            {
                _mutex.Dispose();
                _mutex = null;
                return SingleInstanceStatus.AlreadyRunning;
            }
        }
        catch (AbandonedMutexException)
        {
            // 前のプロセスが解放せずに落ちた場合。所有権は得られている。
            _logger.LogInformation("放棄されたミューテックスを引き継ぎました。");
        }

        return SingleInstanceStatus.Primary;
    }

    /// <summary>表示要求を待ち受ける。1 つ目のインスタンスが呼ぶ。</summary>
    public void StartListening()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_serverTask is not null)
        {
            return;
        }

        _serverShutdown = new CancellationTokenSource();
        _serverTask = Task.Run(() => ListenAsync(_serverShutdown.Token));

        // 最初のパイプができるまで待つ。ここで戻ってしまうと、直後に起動した 2 つ目が
        // 待ち受けの無いパイプへつなぎにいって無駄に 2 秒待つことになる。
        _listening.Task.Wait(TimeSpan.FromSeconds(5));
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                // コンストラクタの時点でパイプの実体はできている。ここで待ち受け開始とみなす。
                _listening.TrySetResult();

                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                using var reader = new StreamReader(server, leaveOpen: true);
                using var writer = new StreamWriter(server, leaveOpen: true) { AutoFlush = true };

                // ハンドシェイク。自分の PID を伝え、相手に前面化の権利を譲ってもらう。
                await writer.WriteLineAsync(
                    Environment.ProcessId.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);

                var command = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (string.Equals(command, ShowCommand, StringComparison.Ordinal))
                {
                    ActivationRequested?.Invoke();
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // 接続が切れただけ。待ち受けは続ける。
                _logger.LogDebug(ex, "表示要求の待ち受けで接続が切れました。");
            }
        }
    }

    /// <summary>
    /// 既存インスタンスへ表示要求を送る。2 つ目のインスタンスが呼ぶ。
    /// </summary>
    /// <remarks>
    /// パイプサーバが立つ前に来た場合はタイムアウトして黙って終了する。
    /// 利用者から見ると「何も起きない」が、1 つ目の起動処理は続いている。
    /// </remarks>
    /// <returns>送れたか。送れなくても呼び出し元は終了する。</returns>
    public bool RequestActivation()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut);
            client.Connect((int)SendTimeout.TotalMilliseconds);

            using var reader = new StreamReader(client, leaveOpen: true);
            using var writer = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };

            // 既存プロセスの PID を受け取り、前面化の権利を譲る。
            if (int.TryParse(reader.ReadLine(), CultureInfo.InvariantCulture, out var existingProcessId))
            {
                NativeMethods.AllowSetForegroundWindow(existingProcessId);
            }

            writer.WriteLine(ShowCommand);
            return true;
        }
        catch (TimeoutException)
        {
            _logger.LogInformation("既存インスタンスへの表示要求がタイムアウトしました。");
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogInformation(ex, "既存インスタンスへ表示要求を送れませんでした。");
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _serverShutdown?.Cancel();

        try
        {
            // 待ち受けを起こすため、自分でつないで切る。
            using var wake = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut);
            wake.Connect(100);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
        }

        try
        {
            _serverTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _serverShutdown?.Dispose();

        if (_mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // 所有していない場合。解放の目的は果たされている。
            }

            _mutex.Dispose();
            _mutex = null;
        }
    }
}
