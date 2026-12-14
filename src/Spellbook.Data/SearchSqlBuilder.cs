using System.Text;
using Spellbook.Core.Search;
using Spellbook.Core.Text;
using Spellbook.Core.Time;

namespace Spellbook.Data;

/// <summary>組み立てた SQL と、そこへ渡すパラメータ。</summary>
public sealed record SearchCommandDefinition(
    string Sql,
    IReadOnlyList<KeyValuePair<string, object?>> Parameters);

/// <summary>
/// 検索 SQL の組み立て。
/// </summary>
/// <remarks>
/// <para>
/// 絞り込み → <c>GROUP BY target_path_key</c> → <c>HAVING</c> によるキーセットページング →
/// <c>ORDER BY</c> の順で構成する。
/// </para>
/// <para>
/// **集約は <c>MAX(last_used_at)</c> ちょうど 1 つに保つこと。** 表示に使う
/// <c>target_path</c> / <c>display_name</c> / アイコン情報は集約されないベアカラムで、
/// SQLite が「<c>min()</c> または <c>max()</c> の集約がちょうど 1 つあるとき」に限り
/// 最大値を持つ行の値を返す仕様に依存している。
/// <c>HAVING</c> と <c>ORDER BY</c> で別名を参照しているのも、<c>MAX()</c> の出現を 1 つに保つため。
/// </para>
/// </remarks>
public static class SearchSqlBuilder
{
    /// <summary>初回の取得件数。</summary>
    public const int FirstPageSize = 10;

    /// <summary>2 ページ目以降の取得件数。</summary>
    public const int NextPageSize = 20;

    public static SearchCommandDefinition Build(SearchQuery query, SearchCursor? cursor, int limit)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        var parameters = new List<KeyValuePair<string, object?>>();
        var sql = new StringBuilder(
            """
            SELECT  e.target_path_key,
                    e.target_path,
                    e.display_name,
                    e.target_kind,
                    e.extension,
                    e.icon_source_path,
                    e.icon_index,
                    MAX(e.last_used_at) AS max_last_used_at,
                    COUNT(*)            AS source_count
            FROM    recent_entries AS e
            WHERE   1 = 1
            """);

        if (query.Kind != TargetKindFilter.Any)
        {
            var kind = query.Kind == TargetKindFilter.FileOnly
                ? (int)Core.Domain.TargetKind.File
                : (int)Core.Domain.TargetKind.Folder;

            sql.AppendLine().Append("  AND e.target_kind = $kind");
            parameters.Add(new("$kind", kind));
        }

        if (query.Extension is { Length: > 0 } extension)
        {
            sql.AppendLine().Append("  AND e.extension = $ext");
            parameters.Add(new("$ext", extension));
        }

        if (query.AccessedFrom is { } from)
        {
            sql.AppendLine().Append("  AND e.last_used_date >= $from");
            parameters.Add(new("$from", Timestamps.ToDateKey(from)));
        }

        if (query.AccessedTo is { } to)
        {
            sql.AppendLine().Append("  AND e.last_used_date <= $to");
            parameters.Add(new("$to", Timestamps.ToDateKey(to)));
        }

        // 存在状態は WHERE 側で落とす。**HAVING へ集約として持ち込まない。**
        // MIN/MAX を 1 つ足すと、上の remarks のベアカラムの前提が崩れる。
        sql.AppendLine().Append(
            query.LinkState == LinkStateFilter.MissingOnly
                ? "  AND e.link_state = $missing"
                : "  AND e.link_state <> $missing");

        parameters.Add(new("$missing", (int)Core.Domain.LinkState.Missing));

        // 非表示も WHERE 側で落とす。存在状態とは独立した軸で、
        // /reveal と /missing は併用できる。**ここでも HAVING へ持ち込まない。**
        switch (query.Visibility)
        {
            case VisibilityFilter.VisibleOnly:
                sql.AppendLine().Append("  AND e.target_visible = 1");
                break;

            case VisibilityFilter.HiddenOnly:
                sql.AppendLine().Append("  AND e.target_visible = 0");
                break;

            // All（/all）は条件を付けない。隠したかどうかを問わない。
        }

        // 検索語は AND で結合し、1 語につき「表示名 OR パス」で判定する。
        // 設定でパスを外している場合は表示名だけに当てる。
        // 除外語は同じ条件を NOT で当てる。
        for (var i = 0; i < query.Terms.Count; i++)
        {
            var term = query.Terms[i];
            var name = $"$term{i}";

            sql.AppendLine().Append("  AND ");

            if (term.IsExcluded)
            {
                sql.Append("NOT ");
            }

            sql.Append("(e.display_name_key LIKE ").Append(name).Append(@" ESCAPE '\'");

            if (query.Target == TermTarget.NameAndPath)
            {
                sql.Append(" OR e.target_path_key LIKE ").Append(name).Append(@" ESCAPE '\'");
            }

            sql.Append(')');

            // パターンはパーサが組み立て済み（ワイルドカードの変換を含む）。
            parameters.Add(new(name, term.Pattern));
        }

        sql.AppendLine().Append("GROUP BY e.target_path_key");

        if (cursor is not null)
        {
            sql.AppendLine()
                .Append(
                    """
                    HAVING  max_last_used_at < $cursorLastUsedAt
                         OR (max_last_used_at = $cursorLastUsedAt AND e.target_path_key > $cursorPathKey)
                    """);

            parameters.Add(new("$cursorLastUsedAt", Timestamps.Format(cursor.LastUsedAt)));
            parameters.Add(new("$cursorPathKey", cursor.TargetPathKey));
        }

        sql.AppendLine()
            .AppendLine("ORDER BY max_last_used_at DESC, e.target_path_key ASC")
            .Append("LIMIT $limit;");

        parameters.Add(new("$limit", limit));

        return new SearchCommandDefinition(sql.ToString(), parameters);
    }
}
