using System.Globalization;
using System.Text;

namespace Spellbook.Core.Text;

/// <summary>
/// 正規化キー（<c>target_path_key</c> / <c>display_name_key</c>）と検索語の正規化。
/// </summary>
/// <remarks>
/// DB 書き込みと検索語の双方で同じ関数を使うことで、SQL 側で <c>LOWER()</c> を呼ばずに索引を効かせる。
/// パス区切りの <c>/</c> → <c>\</c> 変換や相対パス解決は行わない。
/// </remarks>
public static class TextNormalizer
{
    /// <summary>
    /// 表示名・検索語の正規化。NFC → 小文字化。
    /// </summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var composed = value.IsNormalized(NormalizationForm.FormC)
            ? value
            : value.Normalize(NormalizationForm.FormC);

        return composed.ToLowerInvariant();
    }

    /// <summary>
    /// 対象パスの正規化。NFC → 小文字化 → 末尾のディレクトリ区切りを 1 つだけ除去。
    /// ルート（<c>c:\</c>、<c>\\</c>）は除去しない。
    /// </summary>
    public static string NormalizePath(string? path)
    {
        var normalized = Normalize(path);
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        var last = normalized[^1];
        if (last is not ('\\' or '/'))
        {
            return normalized;
        }

        var stripped = normalized[..^1];
        return IsRoot(stripped) ? normalized : stripped;
    }

    /// <summary>
    /// 末尾区切りを除去した結果がルートを表すか。除去するとパスの意味が変わる形を判定する。
    /// </summary>
    /// <remarks>
    /// <c>c:\</c> から区切りを外した <c>c:</c> は「ドライブ相対」を意味する別のパスになるため除去しない。
    /// 区切りだけが残る形（<c>\</c>、<c>\\</c>）も同様に扱う。
    /// </remarks>
    private static bool IsRoot(string stripped)
    {
        if (stripped.Length == 0)
        {
            return true;
        }

        // "c:" の形（ドライブレター + コロン）
        if (stripped.Length == 2 && stripped[1] == ':' && char.IsLetter(stripped[0]))
        {
            return true;
        }

        // 区切りのみが残る形
        foreach (var c in stripped)
        {
            if (c is not ('\\' or '/'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// <c>LIKE</c> の特殊文字をエスケープする。エスケープ文字は <c>\</c>。
    /// </summary>
    public static string EscapeLikePattern(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        var builder = new StringBuilder(value.Length + 8);
        foreach (var c in value)
        {
            if (c is '%' or '_' or '\\')
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 対象パスの最終セグメント（表示名）を取り出す。末尾の区切りは無視する。
    /// </summary>
    /// <remarks>
    /// <see cref="System.IO.Path"/> を使わないのは、Core をファイルシステム API から切り離すため。
    /// </remarks>
    public static string GetDisplayName(string targetPath)
    {
        ArgumentNullException.ThrowIfNull(targetPath);

        var end = targetPath.Length;
        while (end > 0 && targetPath[end - 1] is '\\' or '/')
        {
            end--;
        }

        if (end == 0)
        {
            return targetPath;
        }

        var start = end;
        while (start > 0 && targetPath[start - 1] is not ('\\' or '/'))
        {
            start--;
        }

        return targetPath[start..end];
    }

    /// <summary>
    /// 対象パスの親フォルダを取り出す。末尾の区切りは無視する。
    /// </summary>
    /// <param name="targetPath">対象パス（原文）。</param>
    /// <returns>
    /// 親フォルダのパス。区切りが 1 つも無い、または既にルートで親が無い場合は <c>null</c>。
    /// </returns>
    /// <remarks>
    /// <para>
    /// 詳細パネルの「親フォルダごと非表示」が使う。
    /// <see cref="System.IO.Path"/> を使わないのは <see cref="GetDisplayName"/> と同じ理由。
    /// </para>
    /// <para>
    /// **ルートは返すが、ルートの親は返さない。**<c>C:\a.txt</c> の親は <c>C:\</c>、
    /// <c>C:\</c> の親は <c>null</c>。区切りを落とすとドライブ相対の別のパスになるため、
    /// ルートでは区切りを残す（<see cref="NormalizePath"/> と同じ扱い）。
    /// </para>
    /// </remarks>
    public static string? GetParentPath(string targetPath)
    {
        ArgumentNullException.ThrowIfNull(targetPath);

        var end = targetPath.Length;
        while (end > 0 && targetPath[end - 1] is '\\' or '/')
        {
            end--;
        }

        if (end == 0)
        {
            // 区切りだけのパス（`\`、`\\`）。これ以上たどれない。
            return null;
        }

        var separator = end;
        while (separator > 0 && targetPath[separator - 1] is not ('\\' or '/'))
        {
            separator--;
        }

        if (separator == 0)
        {
            // 区切りが 1 つも無い（相対パス、あるいはパスの体を成していない）。
            return null;
        }

        // 区切りを 1 つ残した形。`C:\a.txt` → `C:\`、`C:\dir\a.txt` → `C:\dir\`。
        var parent = targetPath[..separator];

        // ルート自身（`C:\`、`\\server\share\` の手前の形）を渡された場合は親が無い。
        return NormalizePath(parent) == NormalizePath(targetPath) ? null : parent;
    }

    /// <summary>
    /// 対象パスから拡張子（小文字・ドットなし）を取り出す。拡張子がなければ空文字。
    /// </summary>
    public static string GetExtension(string targetPath)
    {
        var name = GetDisplayName(targetPath);
        var dot = name.LastIndexOf('.');
        if (dot <= 0 || dot == name.Length - 1)
        {
            return string.Empty;
        }

        return name[(dot + 1)..].ToLowerInvariant();
    }

    /// <summary>正規化済みの検索語を部分一致の <c>LIKE</c> パターンへ変換する。</summary>
    public static string ToContainsPattern(string normalizedTerm) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"%{EscapeLikePattern(normalizedTerm)}%");

    /// <summary>
    /// 検索語を <c>LIKE</c> パターンへ変換する。
    /// </summary>
    /// <param name="normalizedTerm">正規化済みの検索語。</param>
    /// <param name="expandWildcards">
    /// <c>*</c> を任意長、<c>?</c> を 1 文字として扱うか。引用符で囲んだ語では <c>false</c>。
    /// </param>
    /// <remarks>
    /// **エスケープしてから置き換える。** 順序が逆だと、置き換えて作った <c>%</c> を
    /// 自分でエスケープしてしまい、ワイルドカードが効かない。
    /// </remarks>
    public static string ToSearchPattern(string normalizedTerm, bool expandWildcards)
    {
        ArgumentNullException.ThrowIfNull(normalizedTerm);

        var escaped = EscapeLikePattern(normalizedTerm);

        if (expandWildcards)
        {
            escaped = escaped.Replace('*', '%').Replace('?', '_');
        }

        return string.Create(CultureInfo.InvariantCulture, $"%{escaped}%");
    }
}
