using System.Runtime.Versioning;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Core.Settings;

namespace Spellbook.Platform.Windows.Settings;

/// <param name="Settings">読み込んだ設定。</param>
/// <param name="Corrections">補正した内容。設定画面へ表示し、ログへ記録する。</param>
/// <param name="Quarantined">退避したファイルのパス。退避していなければ <c>null</c>。</param>
public sealed record SettingsLoadResult(
    Core.Settings.Settings Settings,
    IReadOnlyList<SettingsCorrection> Corrections,
    string? Quarantined);

/// <summary>
/// 設定ファイルの読み書き。
/// </summary>
/// <remarks>
/// <para>
/// 一時ファイルへ書いてから <c>File.Move</c> で置換する。書き込み中の電源断で設定を失わないため。
/// </para>
/// <para>
/// **配布フォルダには一切書き込まない。** 保存先は <c>%LOCALAPPDATA%\Spellbook\</c>。
/// </para>
/// <para>
/// **設定の破損でアプリが起動できない状態にはしない**。
/// 解析できないファイルは <c>.bak</c> へ退避し、既定値で起動する。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class SettingsService
{
    public const string FileName = "settings.json";

    public const string BackupFileName = "settings.json.bak";

    /// <summary>BOM なしの UTF-8。</summary>
    private static readonly UTF8Encoding FileEncoding = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _filePath;
    private readonly ILogger _logger;

    public SettingsService(string? filePath = null, ILogger<SettingsService>? logger = null)
    {
        _filePath = filePath ?? Path.Combine(DefaultDirectory, FileName);
        _logger = logger ?? NullLogger<SettingsService>.Instance;
    }

    /// <summary><c>%LOCALAPPDATA%\Spellbook</c>。設定と DB の置き場所。</summary>
    public static string DefaultDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Spellbook");

    public string FilePath => _filePath;

    /// <summary>設定を読み込む。存在しなければ既定値を返す。</summary>
    public SettingsLoadResult Load()
    {
        string json;
        try
        {
            json = File.ReadAllText(_filePath, FileEncoding);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // 初回起動。firstRunPromptShown = false のまま既定値で始める。
            //
            // window 節も既定値を持たせる。**持たせないと初期生成の直後に消える。**
            // 起動時は「読む → 無ければ書く」の順で、読んだ設定はその後の保存でも使い回される。
            // ここが null のままだと、初期生成では節が書かれるのに、続く保存（初回ポップアップの
            // 応答など）が節の無い状態で上書きしてしまう。
            return new SettingsLoadResult(
                Core.Settings.Settings.Default with { Window = new Core.Settings.WindowSettings() },
                [],
                null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "設定ファイルを読めませんでした。既定値で起動します: {Path}", _filePath);
            return new SettingsLoadResult(Core.Settings.Settings.Default, [], null);
        }

        if (!SettingsJson.TryDeserialize(json, out var parsed))
        {
            _logger.LogWarning("設定ファイルを解析できませんでした。既定値で起動します: {Path}", _filePath);
            return new SettingsLoadResult(
                Core.Settings.Settings.Default,
                [new SettingsCorrection(FileName, "設定ファイルを解析できなかったため、既定値で起動しました。")],
                Quarantine());
        }

        var validation = SettingsValidator.Validate(parsed);

        return new SettingsLoadResult(
            validation.Settings,
            validation.Corrections,
            validation.RequiresQuarantine ? Quarantine() : null);
    }

    /// <summary>
    /// 設定を保存する。一時ファイルへ書いてから置換する。
    /// </summary>
    /// <returns>保存できたか。</returns>
    public bool Save(Core.Settings.Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var directory = Path.GetDirectoryName(_filePath);
        var temporaryPath = _filePath + ".tmp";

        // 初期生成のときだけ window 節をひな型として書く。
        // 2 回目以降は読み込んだ値をそのまま書き戻すだけで、こちらからは作らない。
        // 利用者が節ごと削った場合に、保存のたびに生え直すのを避けるため。
        var toWrite = File.Exists(_filePath)
            ? settings
            : settings with { Window = settings.Window ?? new Core.Settings.WindowSettings() };

        try
        {
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(temporaryPath, SettingsJson.Serialize(toWrite), FileEncoding);
            File.Move(temporaryPath, _filePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "設定ファイルを保存できませんでした: {Path}", _filePath);

            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException)
            {
                // 一時ファイルが残っても次回の保存で上書きされる。
            }

            return false;
        }
    }

    /// <summary>解析できない・未知の版のファイルを <c>.bak</c> へ退避する。</summary>
    private string? Quarantine()
    {
        var directory = Path.GetDirectoryName(_filePath);
        var backupPath = string.IsNullOrEmpty(directory)
            ? BackupFileName
            : Path.Combine(directory, BackupFileName);

        try
        {
            File.Move(_filePath, backupPath, overwrite: true);
            _logger.LogInformation("設定ファイルを退避しました: {Path}", backupPath);
            return backupPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "設定ファイルを退避できませんでした: {Path}", _filePath);
            return null;
        }
    }
}
