using System.ComponentModel;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Spellbook.Core.Time;

namespace Spellbook.Platform.Windows.Logging;

/// <summary>
/// <c>Microsoft.Extensions.Logging</c> のファイル出力プロバイダ。
/// </summary>
[ProviderAlias("File")]
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly FileLoggerOptions _options;
    private readonly FileLogWriter _writer;
    private readonly Func<Exception, string?>? _describeException;

    /// <param name="options">出力先・水準・保持日数。</param>
    /// <param name="describeException">
    /// 例外に併記する補足（<c>SqliteErrorCode=5</c> など）を返す。補足が無ければ <c>null</c>。
    /// Platform が参照しないライブラリの例外を、型で受けて書けるように外から渡す。
    /// </param>
    public FileLoggerProvider(FileLoggerOptions options, Func<Exception, string?>? describeException = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _writer = new FileLogWriter(options);
        _describeException = describeException;
    }

    public FileLogWriter Writer => _writer;

    public ILogger CreateLogger(string categoryName) =>
        new FileLogger(categoryName, _options, _writer, _describeException);

    public void Dispose() => _writer.DisposeAsync().AsTask().GetAwaiter().GetResult();

    private sealed class FileLogger(
        string category,
        FileLoggerOptions options,
        FileLogWriter writer,
        Func<Exception, string?>? describeException) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel != LogLevel.None && logLevel >= options.MinimumLevel;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            ArgumentNullException.ThrowIfNull(formatter);

            // 形式は {時刻} [{水準}] {カテゴリ} {メッセージ}
            var builder = new StringBuilder()
                .Append(Timestamps.Format(DateTimeOffset.Now))
                .Append(" [").Append(Abbreviate(logLevel)).Append("] ")
                .Append(category)
                .Append(' ')
                .Append(formatter(state, exception));

            if (exception is not null)
            {
                AppendException(builder, exception, describeException);
            }

            writer.Write(builder.ToString());
        }

        /// <summary>
        /// 例外は種別・メッセージ・スタックトレースをそのまま記録する。
        /// </summary>
        /// <remarks>
        /// <c>Win32Exception</c> は <c>NativeErrorCode</c> を併記する。型で受けられない例外の補足
        /// （<c>SqliteException</c> の <c>SqliteErrorCode</c> など）は <paramref name="describeException"/>
        /// が返す。原因の切り分けに要るため。
        /// </remarks>
        private static void AppendException(
            StringBuilder builder, Exception exception, Func<Exception, string?>? describeException)
        {
            builder.AppendLine().Append("  ").Append(exception.GetType().FullName).Append(": ")
                .Append(exception.Message);

            if (exception is Win32Exception win32)
            {
                builder.Append(string.Create(
                    CultureInfo.InvariantCulture, $" (NativeErrorCode={win32.NativeErrorCode})"));
            }

            // Platform は SQLite のパッケージを参照しないので、SqliteException の補足は外から受け取る。
            // 反射でプロパティを読まない。Native AOT のトリミングで発行が止まる。
            if (describeException?.Invoke(exception) is { Length: > 0 } detail)
            {
                builder.Append(" (").Append(detail).Append(')');
            }

            if (exception.StackTrace is { Length: > 0 } stackTrace)
            {
                builder.AppendLine().Append(stackTrace);
            }

            if (exception.InnerException is { } inner)
            {
                AppendException(builder, inner, describeException);
            }
        }

        private static string Abbreviate(LogLevel level) =>
            level switch
            {
                LogLevel.Trace => "TRACE",
                LogLevel.Debug => "DEBUG",
                LogLevel.Information => "INFO",
                LogLevel.Warning => "WARN",
                LogLevel.Error => "ERROR",
                LogLevel.Critical => "CRIT",
                _ => "NONE",
            };
    }
}
