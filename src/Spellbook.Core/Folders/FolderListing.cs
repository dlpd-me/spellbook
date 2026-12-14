using Spellbook.Core.Text;

namespace Spellbook.Core.Folders;

/// <summary>
/// 列挙済みの 1 階層を、画面へ出す形へ整える。
/// </summary>
/// <remarks>
/// <para>
/// **ファイルシステムへは触れない。**入力は列挙が返した配列で、並べ替え・絞り込み・
/// 追加読み込みはすべてこの配列の上で行う。**絞り込みは常に階層全体へ効く**。
/// 表示済みの範囲だけを絞ると、21 件目以降に一致する項目が黙って出てこない。
/// </para>
/// <para>
/// 親フォルダへの行（「..」）はここでは持たない。パスを持たない特別な行で、
/// 絞り込みの対象にもならないため、画面側（<c>FolderPanel</c>）が先頭へ足す。
/// </para>
/// </remarks>
public sealed class FolderListing
{
    /// <summary>
    /// 最初に出す件数（**初期ウィンドウで収まる数**）。
    /// </summary>
    /// <remarks>
    /// 1 行 30 で 480 の高さに 16 件。**行の高さを変えたらここも変える。**
    /// 少ないと最初の表示に空きが出て、多いと出したそばから隠れる。
    /// </remarks>
    public const int FirstPageSize = 16;

    /// <summary>追加読み込みの単位。結果一覧（<c>MainViewModel.NextPageSize</c>）と揃える。</summary>
    public const int NextPageSize = 20;

    private readonly IReadOnlyList<FolderEntry> _all;

    private IReadOnlyList<FolderEntry> _matched;
    private string _filter = string.Empty;
    private bool _showHiddenItems;
    private int _take = FirstPageSize;

    /// <param name="entries">
    /// **並べ替え済みの** 1 階層の内容。ここでは並べ替えない。
    /// 並べ替えはエクスプローラーと同じ規則にする必要があり、Windows の API
    /// （<c>StrCmpLogicalW</c>）に依存するため <c>Spellbook.Platform.Windows</c> の
    /// <c>FolderEntrySorter</c> が行う。
    /// </param>
    /// <param name="showHiddenItems">隠し・システム属性の項目も出すか（設定）。</param>
    public FolderListing(IReadOnlyList<FolderEntry> entries, bool showHiddenItems = false)
    {
        ArgumentNullException.ThrowIfNull(entries);

        _all = entries;
        _showHiddenItems = showHiddenItems;
        _matched = Match();
    }

    /// <summary>絞り込みに一致する件数（表示している件数ではない）。</summary>
    public int MatchedCount => _matched.Count;

    /// <summary>隠し項目を除いた、この階層の件数。上部の件数表示に使う。</summary>
    public int VisibleCount => _showHiddenItems ? _all.Count : _all.Count(e => !e.IsHidden);

    /// <summary>まだ出していない項目があるか。</summary>
    public bool HasMore => _take < _matched.Count;

    /// <summary>いまの絞り込み。</summary>
    public string Filter => _filter;

    /// <summary>いま画面へ出す並び。</summary>
    public IReadOnlyList<FolderEntry> Visible =>
        _take >= _matched.Count ? _matched : _matched.Take(_take).ToArray();

    /// <summary>
    /// 絞り込みを変える。**表示件数は先頭へ戻す。**
    /// </summary>
    /// <returns>絞り込みが変わったか。</returns>
    public bool SetFilter(string? filter)
    {
        var normalized = TextNormalizer.Normalize(filter);
        if (normalized == _filter)
        {
            return false;
        }

        _filter = normalized;
        _take = FirstPageSize;
        _matched = Match();
        return true;
    }

    /// <summary>
    /// 隠し項目の表示を切り替える。
    /// </summary>
    /// <remarks>
    /// **再列挙しない**。属性は列挙の時点で持っているので、
    /// 同じ配列から出し分けるだけで済む。ネットワーク上のフォルダで読み直すと、
    /// チェックボックス 1 つの操作が数秒の待ちになる。
    /// </remarks>
    /// <returns>表示が変わったか。</returns>
    public bool SetShowHiddenItems(bool showHiddenItems)
    {
        if (_showHiddenItems == showHiddenItems)
        {
            return false;
        }

        _showHiddenItems = showHiddenItems;
        _take = FirstPageSize;
        _matched = Match();
        return true;
    }

    /// <summary>
    /// 指定したパスの項目が表示に入るまでページを伸ばす。
    /// </summary>
    /// <returns>その項目が表示に入っているか。絞り込みや隠し指定で外れていれば <c>false</c>。</returns>
    /// <remarks>
    /// 親フォルダへ上がったときに、元いたフォルダを選ぶために使う。**16 件目以降にいることが
    /// ある**ので、選ぶだけでは足りず、そこまで出す必要がある。
    /// </remarks>
    public bool EnsureVisible(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var key = TextNormalizer.NormalizePath(path);
        var index = -1;

        for (var i = 0; i < _matched.Count; i++)
        {
            if (TextNormalizer.NormalizePath(_matched[i].Path) == key)
            {
                index = i;
                break;
            }
        }

        if (index < 0)
        {
            return false;
        }

        if (index >= _take)
        {
            // ページの区切りに合わせる。半端な件数で止めると、続きの読み込みが 1 回ずれる。
            var pages = (int)Math.Ceiling((index + 1 - FirstPageSize) / (double)NextPageSize);
            _take = Math.Min(FirstPageSize + (pages * NextPageSize), _matched.Count);
        }

        return true;
    }

    /// <summary>次のページを出す。</summary>
    /// <returns>件数が増えたか。</returns>
    public bool LoadMore()
    {
        if (!HasMore)
        {
            return false;
        }

        _take = Math.Min(_take + NextPageSize, _matched.Count);
        return true;
    }

    private IReadOnlyList<FolderEntry> Match()
    {
        var source = _showHiddenItems ? _all : _all.Where(e => !e.IsHidden);

        if (_filter.Length == 0)
        {
            return [.. source];
        }

        // 表示名の部分一致だけ。ワイルドカードも除外もコマンドも解釈しない（要件）。
        return [.. source.Where(e => e.NameKey.Contains(_filter, StringComparison.Ordinal))];
    }
}
