using System.Text;

namespace Spellbook.Core.Text;

/// <summary>
/// 一覧に表示するパスの省略。
/// </summary>
/// <remarks>
/// <para>
/// 表示対象は対象自身の名前を除いた**親ディレクトリ**。要件の「親フォルダ名とルートを確認できる表示」に対応する。
/// </para>
/// <para>
/// Core は描画幅を知らないため、長い順の候補列を返し、収まるかどうかの判定は呼び出し側に委ねる。
/// 中央省略で文字を欠けさせないよう、候補はセグメント単位でのみ短くする。
/// </para>
/// </remarks>
public static class PathEllipsizer
{
    private const string Ellipsis = " … ";

    /// <summary>省略しない親ディレクトリのパス。末尾に区切りを付ける。</summary>
    public static string GetParentDirectory(string targetPath)
    {
        ArgumentNullException.ThrowIfNull(targetPath);
        return GetCandidates(targetPath)[0];
    }

    /// <summary>
    /// 表示候補を長い順に返す。先頭が省略なし、末尾が最も短い形。
    /// </summary>
    /// <remarks>
    /// <list type="number">
    ///   <item><description>親ディレクトリのフルパス</description></item>
    ///   <item><description>ルート + <c> … </c> + 末尾 n−1 セグメント、n−2、… と **1 段ずつ**短くしていき、末尾 1 セグメントまで</description></item>
    /// </list>
    /// **ルートは最短の候補でも残す**。要件がドライブ文字と UNC ルートの表示を求めているため。
    /// 末尾セグメントだけの形を足すのは、ルートを持たないパス（相対パス）のときに限る。
    /// **段階を飛ばさない**。「フルパスの次が末尾 2 セグメント」だと、幅が余っていても
    /// 深いパスが一気に 2 段まで落ちる。呼び出し側は収まる最初の候補を採るため、
    /// 候補が粗いとその分だけ余分に短くなる。
    ///
    /// 同じ文字列になる候補は重複させない。
    /// </remarks>
    public static IReadOnlyList<string> GetCandidates(string targetPath)
    {
        ArgumentNullException.ThrowIfNull(targetPath);

        var (rootWithSeparator, segments) = Split(targetPath);

        // 最終セグメントは対象自身の名前。表示対象から外す。
        if (segments.Count > 0)
        {
            segments.RemoveAt(segments.Count - 1);
        }

        if (segments.Count == 0)
        {
            return [rootWithSeparator.Length > 0 ? rootWithSeparator : targetPath];
        }

        var candidates = new List<string> { Build(rootWithSeparator, segments, segments.Count, ellipsize: false) };

        // 末尾から 1 段ずつ落とす。収まる範囲でできるだけ多くのセグメントを残すため。
        for (var keep = segments.Count - 1; keep >= 1; keep--)
        {
            Add(candidates, Build(rootWithSeparator, segments, keep, ellipsize: true));
        }

        // **ルートは落とさない**。要件が「パスが長い場合でもルートを確認できる表示」
        // 「ドライブパスではドライブ文字を表示する」「ネットワークパスでは UNC ルートを表示する」
        // と定めているため、最短の候補でもルートは残す。どれも収まらないときは、
        // 呼び出し側が最短候補を採り、はみ出した分は表示側の TextTrimming が引き受ける。
        //
        // ルートを持たないパス（相対パス）のときだけ、末尾セグメントだけの形を足す。
        // 見せるべきルートが無いので " … " を頭に置いても意味がない。
        if (rootWithSeparator.Length == 0)
        {
            Add(candidates, segments[^1] + '\\');
        }

        return candidates;

        // 直前の候補より短くならないものは足さない。
        // ` … \` は 4 文字あるため、セグメントが短いと「省略したのに長い」候補ができる
        // （`C:\a\bb\ccc\dddd\eeeee\` 23 文字 → `C:\ … \bb\ccc\dddd\eeeee\` 25 文字）。
        // 選ばれることはないが、「長い順」という並びの約束が崩れる。
        static void Add(List<string> list, string value)
        {
            if (value.Length >= list[^1].Length || list.Contains(value, StringComparer.Ordinal))
            {
                return;
            }

            list.Add(value);
        }
    }

    /// <summary>
    /// 収まる最初の候補を返す。どれも収まらない場合は最も短い候補を返す。
    /// </summary>
    /// <remarks>
    /// 最短の候補でもルートは残る。収まらないまま返すことがあるので、
    /// 表示側は <c>TextTrimming</c> を併用すること。中央省略で文字を欠けさせないのは
    /// **候補の作り方**で保証しており、末尾が切れる分はこの限りではない。
    /// </remarks>
    /// <param name="targetPath">対象パス。</param>
    /// <param name="fits">与えられた文字列が表示幅に収まるかを判定する。</param>
    public static string Ellipsize(string targetPath, Func<string, bool> fits)
    {
        ArgumentNullException.ThrowIfNull(fits);

        var candidates = GetCandidates(targetPath);
        foreach (var candidate in candidates)
        {
            if (fits(candidate))
            {
                return candidate;
            }
        }

        return candidates[^1];
    }

    private static string Build(string rootWithSeparator, List<string> segments, int keep, bool ellipsize)
    {
        var builder = new StringBuilder(rootWithSeparator);

        if (ellipsize)
        {
            builder.Append(Ellipsis).Append('\\');
        }

        for (var i = segments.Count - keep; i < segments.Count; i++)
        {
            builder.Append(segments[i]).Append('\\');
        }

        return builder.ToString();
    }

    /// <summary>
    /// パスをルートとセグメント列へ分ける。UNC は <c>\\server\share</c> までを 1 単位のルートとする。
    /// </summary>
    /// <returns>末尾に区切りを付けたルートと、それ以降のセグメント列。</returns>
    private static (string RootWithSeparator, List<string> Segments) Split(string path)
    {
        var segments = new List<string>();

        var index = 0;
        var root = string.Empty;

        if (path.Length >= 2 && IsSeparator(path[0]) && IsSeparator(path[1]))
        {
            // UNC: \\server\share
            index = 2;
            var server = ReadSegment(path, ref index);
            var share = ReadSegment(path, ref index);
            root = server.Length == 0
                ? @"\\"
                : share.Length == 0
                    ? @"\\" + server + '\\'
                    : @"\\" + server + '\\' + share + '\\';
        }
        else if (path.Length >= 3 && path[1] == ':' && IsSeparator(path[2]))
        {
            root = path[..2] + '\\';
            index = 3;
        }
        else if (path.Length >= 1 && IsSeparator(path[0]))
        {
            root = "\\";
            index = 1;
        }

        while (index < path.Length)
        {
            var segment = ReadSegment(path, ref index);
            if (segment.Length > 0)
            {
                segments.Add(segment);
            }
        }

        return (root, segments);
    }

    private static string ReadSegment(string path, ref int index)
    {
        while (index < path.Length && IsSeparator(path[index]))
        {
            index++;
        }

        var start = index;
        while (index < path.Length && !IsSeparator(path[index]))
        {
            index++;
        }

        return path[start..index];
    }

    private static bool IsSeparator(char c) => c is '\\' or '/';
}
