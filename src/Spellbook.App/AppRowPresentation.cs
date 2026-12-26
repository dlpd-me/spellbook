using System.Globalization;
using Spellbook.Core.Domain;

namespace Spellbook.App;

/// <summary>
/// アプリランチャーの 1 行の表示値。
/// </summary>
/// <remarks>
/// <see cref="AppEntry"/> を直接束縛せず、表示用の文字列まで作ってから渡す。
/// 「未起動」と「起動 N 回」の書き分けや、パスを持たない項目の代替表示を
/// XAML 側のコンバータへ散らさないため。
/// </remarks>
/// <param name="Entry">元の項目。起動に使う解析名を持つ。</param>
/// <param name="DisplayName">表示名。</param>
/// <param name="LaunchText">起動回数の表示。</param>
/// <param name="LocationText">実体のパス、または種別。</param>
public sealed record AppRow(
    AppEntry Entry,
    string DisplayName,
    string LaunchText,
    string LocationText)
{
    /// <summary>
    /// スクリーンリーダーへ読ませる文字列。画面の並びと同じ「表示名、起動回数、パス」。
    /// </summary>
    /// <remarks>
    /// 行に名前が無いと、支援技術にはこの型の <c>ToString()</c> がそのまま渡る。
    /// </remarks>
    public string AutomationName => $"{DisplayName}、{LaunchText}、{LocationText}";

    /// <summary>パスを持たない項目に出す種別。空欄にしない。</summary>
    public const string NoPathText = "アプリ（実体パスなし）";

    /// <summary>一度も起動していない項目の表示。**「起動 0 回」とは書かない**。</summary>
    public const string NeverLaunchedText = "未起動";

    public static AppRow From(AppEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // アイコンは行が実体化した時点で差し込む（MainWindow.OnAppContainerContentChanging）。
        // ここでは持たない。取得に Shell を叩くため、表示されない行の分まで引くと無駄になる。
        return new AppRow(
            entry,
            entry.DisplayName,
            LaunchTextOf(entry),
            LocationTextOf(entry));
    }

    /// <summary>
    /// 起動回数の表示。
    /// </summary>
    /// <remarks>
    /// 0 回を「起動 0 回」と書かないのは、回数を競う画面ではないため。並んだ数字の 0 に
    /// 意味を持たせない。
    /// </remarks>
    public static string LaunchTextOf(AppEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry.IsNeverLaunched
            ? NeverLaunchedText
            : string.Create(CultureInfo.CurrentCulture, $"起動 {entry.LaunchCount} 回");
    }

    /// <summary>
    /// パスの位置に出す文字列。
    /// </summary>
    /// <remarks>
    /// **空欄にしない。**取得に失敗したのか元から無いのかを見分けられなくなる。
    /// </remarks>
    public static string LocationTextOf(AppEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry.HasTargetPath ? entry.TargetPath : NoPathText;
    }
}
