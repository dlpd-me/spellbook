namespace Spellbook.Core.Settings;

/// <summary>
/// 画面の配色（テーマ）。
/// </summary>
/// <remarks>
/// <para>
/// **既定は <see cref="System"/>**（これまでの唯一の振る舞い）。設定を足しても、
/// 触らない限り今までと同じに見える。
/// </para>
/// <para>
/// 保存は名前で行う（<see cref="AppMode"/> と同じ）。数値だと並びを変えたときに
/// 既存の設定ファイルの意味が変わる。**<see cref="Light"/> と <see cref="Dark"/> は
/// 表示名を「Windows ライト」「Windows ダーク」へ改めたが、名前は変えない**。
/// 変えると 0.1.9 までの設定ファイルが読めなくなる。
/// </para>
/// <para>
/// 表示名・並び・色は <see cref="ThemeCatalog"/> の 1 か所に置く。
/// </para>
/// </remarks>
public enum AppTheme
{
    /// <summary>OS の設定に従う（Windows ライト / Windows ダーク）。</summary>
    System,

    /// <summary>Windows ライト。</summary>
    Light,

    /// <summary>Windows ダーク。</summary>
    Dark,

    /// <summary>TokyoNight ライト（Day）。</summary>
    TokyoNightLight,

    /// <summary>TokyoNight ダーク（Night）。</summary>
    TokyoNightDark,

    /// <summary>GitHub ライト。</summary>
    GitHubLight,

    /// <summary>GitHub ダーク。</summary>
    GitHubDark,

    /// <summary>VSCode ライト（Light Modern）。</summary>
    VSCodeLight,

    /// <summary>VSCode ダーク（Dark Modern）。</summary>
    VSCodeDark,

    /// <summary>
    /// Spellbook。dlpd.me の Spellbook の紹介ページの配色（暗い緑の地に金）から作る。
    /// </summary>
    Spellbook,
}
