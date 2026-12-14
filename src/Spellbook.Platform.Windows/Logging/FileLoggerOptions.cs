using Microsoft.Extensions.Logging;
using Spellbook.Core.Settings;

namespace Spellbook.Platform.Windows.Logging;

/// <summary>ファイルログの設定。</summary>
public sealed record FileLoggerOptions
{
    /// <summary>出力先のフォルダ。既定は <c>%LOCALAPPDATA%\Spellbook\logs</c>。</summary>
    public required string Directory { get; init; }

    /// <summary>出力する最小の水準。</summary>
    public LogLevel MinimumLevel { get; init; } = LogLevel.Information;

    /// <summary>保持日数。<c>0</c> で削除しない。</summary>
    public int RetentionDays { get; init; } = 7;

    /// <summary>1 ファイルの上限。超えたら連番へ切り替える。</summary>
    public long MaxFileSizeBytes { get; init; } = 10 * 1024 * 1024;

    /// <summary>水準を上書きする環境変数。<c>settings.json</c> より優先する。</summary>
    public const string LevelEnvironmentVariable = "SPELLBOOK_LOG_LEVEL";

    /// <summary>
    /// 設定と環境変数から組み立てる。
    /// </summary>
    /// <remarks>
    /// 環境変数があればそちらを優先する。再ビルドや設定ファイルの編集なしで
    /// 詳細ログへ切り替えられるようにするため。
    /// </remarks>
    public static FileLoggerOptions FromSettings(LoggingSettings settings, string directory)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new FileLoggerOptions
        {
            Directory = directory,
            MinimumLevel = ResolveLevel(settings.Level),
            RetentionDays = settings.RetentionDays,
        };
    }

    private static LogLevel ResolveLevel(LogLevelSetting fromSettings)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(LevelEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment)
            && Enum.TryParse<LogLevel>(fromEnvironment.Trim(), ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        return fromSettings switch
        {
            LogLevelSetting.Debug => LogLevel.Debug,
            LogLevelSetting.Warning => LogLevel.Warning,
            LogLevelSetting.Error => LogLevel.Error,
            _ => LogLevel.Information,
        };
    }
}
