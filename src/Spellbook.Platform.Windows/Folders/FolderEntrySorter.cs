using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Spellbook.Core.Folders;

namespace Spellbook.Platform.Windows.Folders;

/// <summary>
/// フォルダパネルの並べ替え。**エクスプローラーと同じ規則にする。**
/// </summary>
/// <remarks>
/// <para>
/// **フォルダが先、ファイルが後。**それぞれ名前の昇順（要件「フォルダパネル」）。
/// この 2 段はエクスプローラーの既定と同じなので変えない。
/// </para>
/// <para>
/// 名前の比較には <c>StrCmpLogicalW</c> を使う。エクスプローラーが使っているものと同じで、
/// **数字を数値として比べる**（<c>file2</c> が <c>file10</c> より前）。序数比較では
/// <c>file10</c> が先に来て、並べ直したように見えていた。
/// </para>
/// <para>
/// **Windows の API に依存するため、この処理は `Spellbook.Core` に置けない。**
/// <c>FolderListing</c> は並び済みの配列を受け取る。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public static class FolderEntrySorter
{
    /// <summary>
    /// 並べ替える。**入力は変更せず、新しい配列を返す。**
    /// </summary>
    public static IReadOnlyList<FolderEntry> Sort(IReadOnlyList<FolderEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        return [.. entries
            .OrderBy(e => e.IsFolder ? 0 : 1)
            .ThenBy(e => e.NameKey, LogicalComparer.Instance)

            // **同点の確定用。**`StrCmpLogicalW` が 0 を返す組み合わせ（正規化で同じキーに
            // なった全角・半角違いなど）で、列挙が返した順に依存させない。
            .ThenBy(e => e.Name, StringComparer.Ordinal)];
    }

    /// <summary>
    /// <c>StrCmpLogicalW</c> による比較子。
    /// </summary>
    /// <remarks>
    /// **正規化済みの名前（<c>NameKey</c>）を渡す前提。**画面の表示名（原文）で並べると、
    /// 全角・半角の違いで検索の当たり方と並びが食い違う（絞り込みも <c>NameKey</c> を見る）。
    /// <c>StrCmpLogicalW</c> はもともと大文字小文字を区別しないので、小文字化済みの
    /// キーを渡しても結果は変わらない。
    /// </remarks>
    private sealed class LogicalComparer : IComparer<string>
    {
        public static readonly LogicalComparer Instance = new();

        public int Compare(string? x, string? y) =>
            (x, y) switch
            {
                (null, null) => 0,
                (null, _) => -1,
                (_, null) => 1,
                _ => StrCmpLogicalW(x, y),
            };
    }

    /// <summary>
    /// エクスプローラーの並べ替えに使われている比較関数（<c>shlwapi.dll</c>）。
    /// </summary>
    /// <remarks>
    /// **ロケールに依存しないわけではない。**エクスプローラーと同じ関数なので同じ環境なら
    /// 一致するが、かなや記号の細かい並びまで環境をまたいで同じとは限らない。
    /// 自動テストで見るのは、環境に依らず成立する性質（数字の自然順）に絞る。
    /// </remarks>
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string psz1, string psz2);
}
