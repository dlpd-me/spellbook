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

    public FileLoggerProvider(FileLoggerOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _writer = new FileLogWriter(options);
    }

    public FileLogWriter Writer => _writer;

    public ILogger CreateLogger(string categoryName) =>
        new FileLogger(categoryName, _options, _writer);

    public void Dispose() => _writer.DisposeAsync().AsTask().GetAwaiter().GetResult();

    private sealed class FileLogger(string category, FileLoggerOptions options, FileLogWriter writer) : ILogger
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
                AppendException(builder, exception);
            }

            writer.Write(builder.ToString());
        }

        /// <summary>
        /// 例外は種別・メッセージ・スタックトレースをそのまま記録する。
        /// </summary>
        /// <remarks>
        /// <c>Win32Exception</c> は <c>NativeErrorCode</c>、<c>SqliteException</c> は
        /// <c>SqliteErrorCode</c> を併記する。原因の切り分けに要るため。
        /// </remarks>
        private static void AppendException(StringBuilder builder, Exception exception)
        {
            builder.AppendLine().Append("  ").Append(exception.GetType().FullName).Append(": ")
                .Append(exception.Message);

            if (exception is Win32Exception win32)
            {
                builder.Append(string.Create(
                    CultureInfo.InvariantCulture, $" (NativeErrorCode={win32.NativeErrorCode})"));
            }

            // SqliteException を型で受けない。Platform は SQLite のパッケージを参照しないため。
            // 同名のプロパティがあれば拾う。
            if (ReadInt32Property(exception, "SqliteErrorCode") is { } sqliteErrorCode)
            {
                builder.Append(string.Create(
                    CultureInfo.InvariantCulture, $" (SqliteErrorCode={sqliteErrorCode})"));
            }

            if (exception.StackTrace is { Length: > 0 } stackTrace)
            {
                builder.AppendLine().Append(stackTrace);
            }

            if (exception.InnerException is { } inner)
            {
                AppendException(builder, inner);
            }
        }

        private static int? ReadInt32Property(object instance, string propertyName)
        {
            var property = instance.GetType().GetProperty(propertyName);

            return property?.PropertyType == typeof(int)
                ? property.GetValue(instance) as int?
                : null;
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
