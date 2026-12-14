using System.Text.Json.Serialization;

namespace Spellbook.Core.Settings;

/// <summary>ログ出力の水準。</summary>
public enum LogLevelSetting
{
    Debug,
    Information,
    Warning,
    Error,
}

/// <summary>全般。</summary>
public sealed record GeneralSettings
{
    /// <summary>ログイン時起動。実体はレジストリ。</summary>
    public bool LaunchAtLogin { get; init; } = true;

    /// <summary>既定でファイルのみ表示・検索する。</summary>
    public bool FilesOnlyByDefault { get; init; } = true;

    /// <summary>
    /// ファイル名だけでなくフルパスも検索対象にする。
    /// </summary>
    /// <remarks>
    /// 既定は <c>true</c>。要件の「通常検索は、ファイル名と対象パスを対象とする」がこの状態。
    /// <c>false</c> にすると表示名だけを見る。
    /// </remarks>
    public bool SearchFullPath { get; init; } = true;

    /// <summary>
    /// 画面再表示時に検索キーワードをクリアしない。
    /// </summary>
    /// <remarks>既定は <c>false</c>（消す）。先読みが用意する内容もこの設定に従う。</remarks>
    public bool KeepSearchTextOnReopen { get; init; }

    /// <summary>
    /// <c>Esc</c> キーで検索キーワードをクリアする。
    /// </summary>
    /// <remarks>既定は <c>false</c>（常に閉じる）。有効時も、検索欄が空なら閉じる。</remarks>
    public bool ClearSearchTextWithEscape { get; init; }

    /// <summary>
    /// 起動直後と再表示で出すモード。
    /// </summary>
    /// <remarks>
    /// 既定は <see cref="AppMode.RecentFiles"/>。**<c>Esc</c> の段 4 の戻り先でもある**。
    /// 変更はその場では表示に反映せず、次の再表示から効く。戻り先だけは保存した時点から変わる。
    /// </remarks>
    public AppMode DefaultMode { get; init; } = AppMode.RecentFiles;

    /// <summary>
    /// 再表示時の初期化タイマーを使う。
    /// </summary>
    /// <remarks>
    /// 既定は <c>false</c>。有効にすると、非表示にしてから
    /// <see cref="ResetTimerMinutes"/> 分が過ぎた再表示を必ず初期化する。
    /// </remarks>
    public bool ResetTimerEnabled { get; init; }

    /// <summary>
    /// 初期化タイマーの分数。**1〜5 の範囲**。
    /// </summary>
    /// <remarks>既定は 1。範囲外は検証で既定へ倒す。</remarks>
    public int ResetTimerMinutes { get; init; } = MinimumResetTimerMinutes;

    /// <summary>選べる分数の下限（要件「メインウィンドウの再表示時初期化タイマー」）。</summary>
    public const int MinimumResetTimerMinutes = 1;

    /// <summary>選べる分数の上限。</summary>
    public const int MaximumResetTimerMinutes = 5;

    /// <summary>
    /// 画面の配色。
    /// </summary>
    /// <remarks>
    /// 既定は <see cref="AppTheme.System"/>（OS に追従。これまでの唯一の振る舞い）。
    /// **切り替えはその場で効く。**再起動を待たせる理由が無い。
    /// </remarks>
    public AppTheme Theme { get; init; } = AppTheme.System;

    /// <summary>初回確認ポップアップの表示済みフラグ。</summary>
    public bool FirstRunPromptShown { get; init; }
}

/// <summary>ショートカット。変更対象はこの 5 つ。</summary>
public sealed record HotkeySettings
{
    public string Global { get; init; } = "Ctrl+Alt+Space";

    public string OpenWithDefaultApp { get; init; } = "Enter";

    public string OpenParentFolder { get; init; } = "Ctrl+Enter";

    public string OpenSettings { get; init; } = "Ctrl+Comma";

    public string CloseWindow { get; init; } = "Escape";

    /// <summary>アプリ内の 4 キー。相互に重複できない。</summary>
    public IEnumerable<(string Name, string Value)> InAppEntries()
    {
        yield return (nameof(OpenWithDefaultApp), OpenWithDefaultApp);
        yield return (nameof(OpenParentFolder), OpenParentFolder);
        yield return (nameof(OpenSettings), OpenSettings);
        yield return (nameof(CloseWindow), CloseWindow);
    }
}

/// <summary>フォルダパネル。</summary>
/// <remarks>
/// **非表示の指定やアプリ一覧と違い、実体は設定ファイルに持つ。**どちらも真偽値 1 つで
/// 件数を持たないため、DB へ置く理由がない。
/// </remarks>
public sealed record FavoriteSettings
{
    /// <summary>
    /// <c>#</c> を付けない語もタグへ当てる。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 既定は <c>false</c>。素の語は表示名と対象パスにだけ当てる。**タグを狙うには
    /// <c>#</c> が要る。**タグと表示名が同じ語を持つと、印が無いと狙い分けられない。
    /// </para>
    /// <para>
    /// オンにしたときのタグ側は**部分一致**にする。印を付けていない以上、
    /// 「狙って書いた」とは限らないため。
    /// </para>
    /// </remarks>
    public bool MatchTagsWithoutHash { get; init; }
}

public sealed record FolderPanelSettings
{
    /// <summary>
    /// 隠し属性・システム属性の項目も出す。
    /// </summary>
    /// <remarks>
    /// 既定は <c>false</c>（出さない）。エクスプローラーの既定と揃える。
    /// 切り替えても再列挙はしない。属性は列挙の時点で持っている。
    /// </remarks>
    public bool ShowHiddenItems { get; init; }

    /// <summary>
    /// <c>Esc</c> で閉じるまで、開いていた階層を覚える。
    /// </summary>
    /// <remarks>
    /// 既定は <c>true</c>。<c>false</c> にすると毎回、選択中の対象の場所から始める。
    /// </remarks>
    public bool KeepLocation { get; init; } = true;
}

/// <summary>ログ。</summary>
public sealed record LoggingSettings
{
    public LogLevelSetting Level { get; init; } = LogLevelSetting.Information;

    /// <summary>保持日数。<c>0</c> で削除しない。</summary>
    public int RetentionDays { get; init; } = 7;
}

/// <summary>
/// 起動直後のウィンドウ位置とサイズ。
/// </summary>
/// <remarks>
/// **アプリケーションはこの節を作らない。ただし設定ファイルの初期生成時だけは既定値で書く**。
/// 以後は読み込んだ値をそのまま書き戻すだけで、実行中の移動・リサイズは反映しない。
/// </remarks>
public sealed record WindowSettings
{
    public const int DefaultWidth = 800;
    public const int DefaultHeight = 600;
    public const int MinimumWidth = 480;
    public const int MinimumHeight = 320;

    public int Width { get; init; } = DefaultWidth;

    public int Height { get; init; } = DefaultHeight;

    /// <summary><c>null</c> はモニタ中央。</summary>
    public int? Left { get; init; }

    public int? Top { get; init; }
}

/// <summary>設定ファイル全体。</summary>
public sealed record Settings
{
    /// <summary>現在のスキーマ版。</summary>
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public GeneralSettings General { get; init; } = new();

    public HotkeySettings Hotkeys { get; init; } = new();

    public LoggingSettings Logging { get; init; } = new();

    public FolderPanelSettings FolderPanel { get; init; } = new();

    public FavoriteSettings Favorites { get; init; } = new();

    /// <summary>
    /// 読み取り専用の節。書き出さないため、保存時は必ず <c>null</c> にする。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WindowSettings? Window { get; init; }

    public static Settings Default { get; } = new();
}
