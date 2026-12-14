using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Spellbook.Core.Settings;

/// <summary>
/// <see cref="Settings"/> のソース生成コンテキスト。書き出しに使う。
/// </summary>
/// <remarks>
/// <c>Microsoft.Extensions.Configuration</c> は使わず <c>System.Text.Json</c> で直接読み書きする。
/// </remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(Settings))]
public sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>設定の JSON 変換。ファイル入出力は含まない（Core はファイルへ触れない）。</summary>
public static class SettingsJson
{
    /// <summary>
    /// 既定のエンコーダは <c>+</c> を <c>+</c> へ escape する。
    /// 設定ファイルは利用者が読んで編集できることを前提にしているため、
    /// ショートカットの表記がそのまま読める形になるよう緩める。
    /// </summary>
    private static readonly JsonSerializerOptions WriteOptions =
        new(SettingsJsonContext.Default.Options)
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>
    /// 設定を JSON 文字列にする。<c>window</c> 節は**保持している値がある場合だけ**書き出す。
    /// </summary>
    /// <remarks>
    /// <para>
    /// アプリケーションはこの節を自分から作らない。作るのは初期生成のときだけで、その判断は
    /// ファイルの有無を知っている側（<c>SettingsService.Save</c>）が行う。
    /// </para>
    /// <para>
    /// **書き出すのは読み込んだ値であって、そのときのウィンドウの大きさではない。**
    /// 実行中の移動・リサイズは設定へ反映しない。読んだ値をそのまま戻すだけなので、
    /// 利用者が手で書いた値が保存操作で消えることも、書き換わることもない。
    /// 節を手で削った場合は、以後も書き戻さない。
    /// </para>
    /// </remarks>
    public static string Serialize(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var typeInfo = (JsonTypeInfo<Settings>)WriteOptions.GetTypeInfo(typeof(Settings));
        return JsonSerializer.Serialize(settings, typeInfo);
    }

    /// <summary>
    /// JSON 文字列を設定へ変換する。JSON として読めない場合のみ <c>false</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// キーごとに読み、**欠落しているキーと型が不正なキーはそれぞれ既定値**にする。
    /// ファイル全体を捨てるのは JSON として解析できないときだけ。
    /// </para>
    /// <para>
    /// ソース生成の逆シリアル化を使わないのは、**プロパティ初期化子が実行されない**ため。
    /// 欠落したキーが既定値ではなく <c>null</c> や <c>false</c> になり、設定の既定値の規則を満たせない。
    /// 書き出し側はソース生成のままでよい。
    /// </para>
    /// </remarks>
    public static bool TryDeserialize(string json, out Settings settings)
    {
        settings = Settings.Default;

        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json, ReadOptions);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var defaults = Settings.Default;

            settings = new Settings
            {
                Version = ReadInt32(root, "version", defaults.Version),
                General = ReadGeneral(GetObject(root, "general"), defaults.General),
                Hotkeys = ReadHotkeys(GetObject(root, "hotkeys"), defaults.Hotkeys),
                Logging = ReadLogging(GetObject(root, "logging"), defaults.Logging),
                FolderPanel = ReadFolderPanel(GetObject(root, "folderPanel"), defaults.FolderPanel),
                Favorites = ReadFavorites(GetObject(root, "favorites"), defaults.Favorites),
                Window = ReadWindow(GetObject(root, "window")),
            };

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static GeneralSettings ReadGeneral(JsonElement? element, GeneralSettings defaults) =>
        element is null
            ? defaults
            : new GeneralSettings
            {
                LaunchAtLogin = ReadBoolean(element.Value, "launchAtLogin", defaults.LaunchAtLogin),
                FilesOnlyByDefault = ReadBoolean(element.Value, "filesOnlyByDefault", defaults.FilesOnlyByDefault),
                SearchFullPath = ReadBoolean(element.Value, "searchFullPath", defaults.SearchFullPath),
                KeepSearchTextOnReopen =
                    ReadBoolean(element.Value, "keepSearchTextOnReopen", defaults.KeepSearchTextOnReopen),
                ClearSearchTextWithEscape =
                    ReadBoolean(element.Value, "clearSearchTextWithEscape", defaults.ClearSearchTextWithEscape),
                DefaultMode = ReadEnum(element.Value, "defaultMode", defaults.DefaultMode),
                ResetTimerEnabled = ReadBoolean(element.Value, "resetTimerEnabled", defaults.ResetTimerEnabled),
                ResetTimerMinutes = ReadInt32(element.Value, "resetTimerMinutes", defaults.ResetTimerMinutes),
                Theme = ReadEnum(element.Value, "theme", defaults.Theme),
                FirstRunPromptShown = ReadBoolean(element.Value, "firstRunPromptShown", defaults.FirstRunPromptShown),
            };

    private static HotkeySettings ReadHotkeys(JsonElement? element, HotkeySettings defaults) =>
        element is null
            ? defaults
            : new HotkeySettings
            {
                Global = ReadString(element.Value, "global", defaults.Global),
                OpenWithDefaultApp = ReadString(element.Value, "openWithDefaultApp", defaults.OpenWithDefaultApp),
                OpenParentFolder = ReadString(element.Value, "openParentFolder", defaults.OpenParentFolder),
                OpenSettings = ReadString(element.Value, "openSettings", defaults.OpenSettings),
                CloseWindow = ReadString(element.Value, "closeWindow", defaults.CloseWindow),
            };

    private static LoggingSettings ReadLogging(JsonElement? element, LoggingSettings defaults) =>
        element is null
            ? defaults
            : new LoggingSettings
            {
                Level = ReadEnum(element.Value, "level", defaults.Level),
                RetentionDays = ReadInt32(element.Value, "retentionDays", defaults.RetentionDays),
            };

    private static FolderPanelSettings ReadFolderPanel(JsonElement? element, FolderPanelSettings defaults) =>
        element is null
            ? defaults
            : new FolderPanelSettings
            {
                ShowHiddenItems = ReadBoolean(element.Value, "showHiddenItems", defaults.ShowHiddenItems),
                KeepLocation = ReadBoolean(element.Value, "keepLocation", defaults.KeepLocation),
            };

    /// <summary>お気に入り。**書き出しているので読み戻す。**</summary>
    private static FavoriteSettings ReadFavorites(JsonElement? element, FavoriteSettings defaults) =>
        element is null
            ? defaults
            : new FavoriteSettings
            {
                MatchTagsWithoutHash =
                    ReadBoolean(element.Value, "matchTagsWithoutHash", defaults.MatchTagsWithoutHash),
            };

    /// <summary>節がある場合にのみ読む。無ければ <c>null</c>。</summary>
    private static WindowSettings? ReadWindow(JsonElement? element)
    {
        if (element is null)
        {
            return null;
        }

        return new WindowSettings
        {
            Width = ReadInt32(element.Value, "width", WindowSettings.DefaultWidth),
            Height = ReadInt32(element.Value, "height", WindowSettings.DefaultHeight),
            Left = ReadNullableInt32(element.Value, "left"),
            Top = ReadNullableInt32(element.Value, "top"),
        };
    }

    private static JsonElement? GetObject(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    private static bool ReadBoolean(JsonElement parent, string name, bool fallback) =>
        parent.TryGetProperty(name, out var value)
        && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : fallback;

    private static string ReadString(JsonElement parent, string name, string fallback) =>
        parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && value.GetString() is { } text
            ? text
            : fallback;

    private static int ReadInt32(JsonElement parent, string name, int fallback) =>
        parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? number
            : fallback;

    private static int? ReadNullableInt32(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number)
            ? number
            : null;

    /// <summary>
    /// 文字列で書かれた列挙値を読む。定義に無い値は**そのキーだけ**既定値へ倒す。
    /// </summary>
    /// <remarks>
    /// <c>Enum.IsDefined</c> まで見るのは、<c>TryParse</c> が数値の文字列（<c>"7"</c>）を
    /// 定義に無いままの値として通すため。
    /// </remarks>
    private static TEnum ReadEnum<TEnum>(JsonElement parent, string name, TEnum fallback)
        where TEnum : struct, Enum =>
        parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
        && Enum.TryParse<TEnum>(value.GetString(), ignoreCase: true, out var parsed)
        && Enum.IsDefined(parsed)
            ? parsed
            : fallback;
}
