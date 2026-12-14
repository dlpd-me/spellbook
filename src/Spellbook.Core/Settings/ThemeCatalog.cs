namespace Spellbook.Core.Settings;

/// <summary>
/// テーマの色。値は <c>#RRGGBB</c>。
/// </summary>
/// <param name="IsDark">土台にする Windows の配色が暗いほうか。既定の部品の色はここから取る。</param>
/// <param name="Background">ウィンドウの地。</param>
/// <param name="Surface">パネル・カード・メニューの地。地より一段浮かせる。</param>
/// <param name="Input">入力欄・ボタンの地。</param>
/// <param name="Stroke">区切り線と枠。</param>
/// <param name="Text">本文の文字。</param>
/// <param name="TextSecondary">補足の文字（パスなど）。</param>
/// <param name="TextTertiary">さらに控えめな文字（見出しの注記・番号など）。</param>
/// <param name="Accent">強調（フォーカス枠・選択の印・進捗）。</param>
/// <param name="OnAccent">強調の上に載る文字。</param>
/// <param name="Hover">一覧の行にポインターが載ったときの地。</param>
/// <param name="Selection">一覧で選んでいる行の地。</param>
/// <param name="TextSelection">入力欄で選んだ文字の地。</param>
public sealed record ThemePalette(
    bool IsDark,
    string Background,
    string Surface,
    string Input,
    string Stroke,
    string Text,
    string TextSecondary,
    string TextTertiary,
    string Accent,
    string OnAccent,
    string Hover,
    string Selection,
    string TextSelection);

/// <summary>テーマ 1 つの表示名と色。</summary>
/// <param name="Theme">設定に保存する値。</param>
/// <param name="DisplayName">設定画面とメニューに出す名前。</param>
/// <param name="Palette">
/// 色。<c>null</c> は Windows の配色そのもの（システムに従う・Windows ライト・Windows ダーク）。
/// </param>
public sealed record ThemeEntry(AppTheme Theme, string DisplayName, ThemePalette? Palette);

/// <summary>
/// 選べるテーマの一覧。**並び・表示名・色はここ 1 か所に置く。**
/// </summary>
/// <remarks>
/// <para>
/// 設定画面のテーマタブと、アイコンの右クリックメニューの両方がこの並びで出す。
/// 片方にだけ足すと、もう片方で選べないテーマが残る。
/// </para>
/// <para>
/// 色は各テーマの元の配色（TokyoNight の Day / Night、GitHub の Primer、VS Code の
/// Light Modern / Dark Modern）から、Spellbook の部品に当たる役割の値を拾ったもの。
/// 元の配色を完全に写すものではない（部品の数がずっと少ない）。
/// </para>
/// </remarks>
public static class ThemeCatalog
{
    public static IReadOnlyList<ThemeEntry> All { get; } =
    [
        new(AppTheme.System, "システムに従う", null),
        new(AppTheme.Light, "Windows ライト", null),
        new(AppTheme.Dark, "Windows ダーク", null),
        new(AppTheme.TokyoNightLight, "TokyoNight ライト", new ThemePalette(
            IsDark: false,
            Background: "#E1E2E7",
            Surface: "#D5D6DB",
            Input: "#F4F4F7",
            Stroke: "#C4C8DA",
            Text: "#3760BF",
            TextSecondary: "#6172B0",
            TextTertiary: "#848CB5",
            Accent: "#2E7DE9",
            OnAccent: "#FFFFFF",
            Hover: "#D0D5E3",
            Selection: "#B7C1E3",
            TextSelection: "#B7C1E3")),
        new(AppTheme.TokyoNightDark, "TokyoNight ダーク", new ThemePalette(
            IsDark: true,
            Background: "#1A1B26",
            Surface: "#16161E",
            Input: "#24283B",
            Stroke: "#292E42",
            Text: "#C0CAF5",
            TextSecondary: "#A9B1D6",
            TextTertiary: "#737AA2",
            Accent: "#7AA2F7",
            OnAccent: "#1A1B26",
            Hover: "#292E42",
            Selection: "#364A82",
            TextSelection: "#364A82")),
        new(AppTheme.GitHubLight, "GitHub ライト", new ThemePalette(
            IsDark: false,
            Background: "#FFFFFF",
            Surface: "#F6F8FA",
            Input: "#F6F8FA",
            Stroke: "#D0D7DE",
            Text: "#1F2328",
            TextSecondary: "#59636E",
            TextTertiary: "#818B98",
            Accent: "#0969DA",
            OnAccent: "#FFFFFF",
            Hover: "#EFF2F5",
            Selection: "#DDF4FF",
            TextSelection: "#B6E3FF")),
        new(AppTheme.GitHubDark, "GitHub ダーク", new ThemePalette(
            IsDark: true,
            Background: "#0D1117",
            Surface: "#161B22",
            Input: "#151B23",
            Stroke: "#30363D",
            Text: "#E6EDF3",
            TextSecondary: "#9198A1",
            TextTertiary: "#6E7681",
            Accent: "#4493F8",
            OnAccent: "#FFFFFF",
            Hover: "#1C2128",
            Selection: "#1F3A5F",
            TextSelection: "#264F78")),
        new(AppTheme.VSCodeLight, "VSCode ライト", new ThemePalette(
            IsDark: false,
            Background: "#F8F8F8",
            Surface: "#FFFFFF",
            Input: "#FFFFFF",
            Stroke: "#E5E5E5",
            Text: "#3B3B3B",
            TextSecondary: "#616161",
            TextTertiary: "#8B8B8B",
            Accent: "#005FB8",
            OnAccent: "#FFFFFF",
            Hover: "#F2F2F2",
            Selection: "#E4E6F1",
            TextSelection: "#ADD6FF")),
        new(AppTheme.VSCodeDark, "VSCode ダーク", new ThemePalette(
            IsDark: true,
            Background: "#1F1F1F",
            Surface: "#181818",
            Input: "#313131",
            Stroke: "#2B2B2B",
            Text: "#CCCCCC",
            TextSecondary: "#9D9D9D",
            TextTertiary: "#868686",
            Accent: "#0078D4",
            OnAccent: "#FFFFFF",
            Hover: "#2A2D2E",
            Selection: "#04395E",
            TextSelection: "#264F78")),

        // dlpd.me の Spellbook の紹介ページ（wp_staging の landing.css、.dlpd-lp--spellbook）。
        // 地・面・文字・補助・線・金はそのまま使い、入力欄はページの背景のぼかしの明るい側、
        // ホバー・選択・文字の選択は地と金から作った。錆色（#C16F46）は使う部品が無い。
        new(AppTheme.Spellbook, "Spellbook", new ThemePalette(
            IsDark: true,
            Background: "#111A16",
            Surface: "#1A2721",
            Input: "#1E2C25",
            Stroke: "#3A3A22",
            Text: "#E9DFCA",
            TextSecondary: "#A7AD97",
            TextTertiary: "#858B77",
            Accent: "#C8A34A",
            OnAccent: "#111A16",
            Hover: "#22332B",
            Selection: "#3D3A24",
            TextSelection: "#5A4A24")),
    ];

    /// <summary>テーマの項目を引く。一覧に無い値（壊れた設定）は「システムに従う」へ落とす。</summary>
    public static ThemeEntry Get(AppTheme theme)
    {
        foreach (var entry in All)
        {
            if (entry.Theme == theme)
            {
                return entry;
            }
        }

        return All[0];
    }

    /// <summary>一覧の中の位置。設定画面の選択肢の並びと対応する。</summary>
    public static int IndexOf(AppTheme theme)
    {
        for (var i = 0; i < All.Count; i++)
        {
            if (All[i].Theme == theme)
            {
                return i;
            }
        }

        return 0;
    }
}
