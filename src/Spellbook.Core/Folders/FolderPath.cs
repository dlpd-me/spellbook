namespace Spellbook.Core.Folders;

/// <summary>
/// フォルダパネルがたどる範囲を決めるパス操作。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Text.TextNormalizer.GetParentPath"/> と役割が違う。あちらは
/// <c>hidden_rules</c> や表示のための「1 つ上」で、**UNC の共有ルートを越えて
/// <c>\\server\</c> を返す。**そこはフォルダではないので、パネルが入ると必ず失敗する。
/// ここでは共有ルート（<c>\\server\share</c>）を親の無い場所として扱う。
/// </para>
/// <para>
/// **存在確認はしない。**形だけで判断する。実在するかは列挙が返す。
/// </para>
/// </remarks>
public static class FolderPath
{
    /// <summary>
    /// たどれる親を返す。ルート（ドライブルート・UNC の共有ルート）では <c>null</c>。
    /// </summary>
    public static string? GetParent(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (IsRoot(path))
        {
            return null;
        }

        var trimmed = TrimTrailingSeparators(path);
        var separator = trimmed.LastIndexOfAny(['\\', '/']);
        if (separator < 0)
        {
            return null;
        }

        var parent = trimmed[..separator];

        // ドライブルートは区切りを残す。`C:` は「ドライブ相対」という別のパスになる。
        if (parent.Length == 2 && parent[1] == ':' && char.IsLetter(parent[0]))
        {
            return parent + "\\";
        }

        // UNC の `\\server` まで削れた場合、その上は無い。
        return IsUncPrefixOnly(parent) ? null : parent;
    }

    /// <summary>
    /// 階層のパスを、**表示と列挙で使う 1 つの形**へ整える。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 末尾の区切りを落とす。ただしドライブルートだけは残す（<c>C:</c> は「ドライブ相対」という
    /// 別のパスになる）。<see cref="Text.TextNormalizer.NormalizePath"/> は検索キー用に
    /// 小文字化するので、画面に出すパスには使えない。
    /// </para>
    /// <para>
    /// **形を揃えないと同じ階層が別物として扱われる。**`C:\work\doc` と `C:\work\doc\` が
    /// 混ざると、履歴が同じ場所を 2 つ積み、覚えている場所とも一致しなくなる。
    /// </para>
    /// </remarks>
    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var trimmed = TrimTrailingSeparators(path);

        if (trimmed.Length == 0)
        {
            return path;
        }

        // ドライブルートは区切りを残す。
        return trimmed.Length == 2 && trimmed[1] == ':' && char.IsLetter(trimmed[0])
            ? trimmed + "\\"
            : trimmed;
    }

    /// <summary>ルート（これ以上たどれない場所）か。</summary>
    public static bool IsRoot(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var trimmed = TrimTrailingSeparators(path);
        if (trimmed.Length == 0)
        {
            return true;
        }

        // `C:` / `C:\`
        if (trimmed.Length == 2 && trimmed[1] == ':' && char.IsLetter(trimmed[0]))
        {
            return true;
        }

        // `\\server`（共有名が無い）と `\\server\share`（共有ルート）
        if (IsUnc(trimmed))
        {
            var body = trimmed[2..];
            var separator = body.IndexOfAny(['\\', '/']);
            if (separator < 0)
            {
                return true;
            }

            return body.IndexOfAny(['\\', '/'], separator + 1) < 0;
        }

        return false;
    }

    /// <summary>UNC パスか。</summary>
    public static bool IsUnc(string path) =>
        path.Length >= 2 && path[0] is '\\' or '/' && path[1] is '\\' or '/';

    /// <summary>子のパスを組み立てる。区切りを 2 つ続けない。</summary>
    public static string Combine(string parent, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parent);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return parent[^1] is '\\' or '/' ? parent + name : parent + "\\" + name;
    }

    private static bool IsUncPrefixOnly(string path) =>
        IsUnc(path) && path[2..].IndexOfAny(['\\', '/']) < 0;

    private static string TrimTrailingSeparators(string path)
    {
        var end = path.Length;
        while (end > 0 && path[end - 1] is '\\' or '/')
        {
            end--;
        }

        // `\\server` の先頭 2 つは区切りだが、削ると UNC でなくなる。
        return end < 2 && IsUnc(path) ? path : path[..end];
    }
}
