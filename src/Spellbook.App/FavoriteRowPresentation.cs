using Spellbook.Core.Domain;

namespace Spellbook.App;

/// <summary>
/// お気に入りの 1 行の表示値。
/// </summary>
/// <remarks>
/// <see cref="FavoriteEntry"/> を直接束縛せず、表示用の文字列まで作ってから渡す。
/// アプリランチャーの <see cref="AppRow"/> と同じ考え方。
/// </remarks>
/// <param name="Entry">元の項目。開くときに使う。</param>
/// <param name="DisplayName">表示名。**ファイル名ではない**（要件）。</param>
/// <param name="Tags">タグ。チップとして並べる。</param>
/// <param name="LocationText">対象パス、または見つからなかった旨。</param>
/// <param name="IsMissing">前に開こうとして見つからなかったか。</param>
public sealed record FavoriteRow(
    FavoriteEntry Entry,
    string DisplayName,
    IReadOnlyList<string> Tags,
    string LocationText,
    bool IsMissing)
{
    /// <summary>スクリーンリーダーへ読ませる文字列。</summary>
    public string AutomationName => AutomationNameOf(DisplayName, Tags, LocationText);

    /// <summary>
    /// 読み上げ名を作る。画面の並びと同じ「表示名、タグ、パス」。
    /// </summary>
    /// <remarks>
    /// 行に名前が無いと、支援技術にはデータの型の <c>ToString()</c> がそのまま渡る。
    /// メイン画面の一覧と管理画面の両方がここを通る。タグが無ければ、その分は読ませない。
    /// </remarks>
    public static string AutomationNameOf(
        string displayName,
        IReadOnlyList<string> tags,
        string locationText)
    {
        ArgumentNullException.ThrowIfNull(tags);

        return string.Join("、", [displayName, .. tags, locationText]);
    }

    public static FavoriteRow From(FavoriteEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // アイコンは行が実体化した時点で差し込む（MainWindow.OnFavoriteContainerContentChanging）。
        return new FavoriteRow(
            entry,
            entry.DisplayName,
            entry.Tags,
            LocationTextOf(entry),
            entry.IsMissing);
    }

    /// <summary>
    /// パスの位置に出す文字列。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **見つからなかった記録があれば、その旨をパスの前に添える**。
    /// 行そのものは残す（要件）。自分で登録したものが黙って消えるのは説明できない。
    /// </para>
    /// <para>
    /// **これはその場の判定ではない。**一覧の表示では存在確認をしない（要件の禁止事項）。
    /// </para>
    /// </remarks>
    public static string LocationTextOf(FavoriteEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry.IsMissing
            ? $"{Messages.FavoriteMissing} — {entry.TargetPath}"
            : entry.TargetPath;
    }
}
