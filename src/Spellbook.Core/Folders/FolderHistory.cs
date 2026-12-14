using Spellbook.Core.Text;

namespace Spellbook.Core.Folders;

/// <summary>
/// フォルダパネルの履歴（<c>Alt+←</c> / <c>Alt+→</c>）。
/// </summary>
/// <remarks>
/// <para>
/// **パネルを開いている間だけ持つ。**閉じたら捨てる。復元すると、次に開いたときの
/// <c>Alt+←</c> が利用者の覚えていない場所へ飛ぶ。
/// </para>
/// <para>
/// **分岐は持たない。**戻った状態から別のフォルダへ移ると、進む先を捨てる
/// （ブラウザの履歴と同じ）。木にすると「進む」が複数になり、キー 1 つでは選べない。
/// </para>
/// </remarks>
public sealed class FolderHistory
{
    private readonly List<string> _entries = [];
    private int _index = -1;

    /// <summary>いま見ている場所。1 度も移動していなければ <c>null</c>。</summary>
    public string? Current => _index >= 0 && _index < _entries.Count ? _entries[_index] : null;

    public bool CanGoBack => _index > 0;

    public bool CanGoForward => _index >= 0 && _index < _entries.Count - 1;

    /// <summary>履歴の件数。テストと診断用。</summary>
    public int Count => _entries.Count;

    /// <summary>
    /// 場所を足す。
    /// </summary>
    /// <remarks>
    /// いまと同じ場所なら積まない。連続で同じ階層へ入ったときに <c>Alt+←</c> が
    /// 空振りするのを避ける。
    /// </remarks>
    /// <returns>積んだか。</returns>
    public bool Push(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (Current is { } current && TextNormalizer.NormalizePath(current) == TextNormalizer.NormalizePath(path))
        {
            return false;
        }

        // 戻った位置から別の場所へ移ったので、進む先は捨てる。
        if (CanGoForward)
        {
            _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
        }

        _entries.Add(path);
        _index = _entries.Count - 1;
        return true;
    }

    /// <summary>1 つ前へ戻る。戻れなければ <c>null</c>。</summary>
    public string? GoBack()
    {
        if (!CanGoBack)
        {
            return null;
        }

        _index--;
        return _entries[_index];
    }

    /// <summary>戻る前へ進む。進めなければ <c>null</c>。</summary>
    public string? GoForward()
    {
        if (!CanGoForward)
        {
            return null;
        }

        _index++;
        return _entries[_index];
    }

    /// <summary>すべて捨てる。パネルを閉じたときに呼ぶ。</summary>
    public void Clear()
    {
        _entries.Clear();
        _index = -1;
    }
}
