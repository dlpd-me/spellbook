using Spellbook.Core.Text;
using Spellbook.Core.Time;

namespace Spellbook.Core.Domain;

/// <summary>
/// <see cref="RecentEntry"/> の派生列を計算する。同期経路と CSV インポートの双方で使う。
/// </summary>
public static class RecentEntryFactory
{
    /// <summary>
    /// 派生列（<c>target_path_key</c> / <c>display_name_key</c> /
    /// <c>shortcut_created_date</c> / <c>last_used_date</c>）を計算し直す。
    /// </summary>
    /// <remarks>
    /// CSV には派生列を出力しないため、インポートでは必ず再計算する。
    /// </remarks>
    public static RecentEntry WithDerived(RecentEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry with
        {
            TargetPathKey = TextNormalizer.NormalizePath(entry.TargetPath),
            DisplayNameKey = TextNormalizer.Normalize(entry.DisplayName),
            ShortcutCreatedDate = Timestamps.ToDateKey(entry.ShortcutCreatedAt),
            LastUsedDate = Timestamps.ToDateKey(entry.LastUsedAt),
        };
    }

    /// <summary>
    /// 最終使用日時を決める。
    /// </summary>
    /// <remarks>
    /// 優先順は <c>shortcut_modified_at</c> → 0 でない <c>link_accessed_at</c> → <c>shortcut_created_at</c>。
    /// ヘッダの <c>AccessTime</c> を第一候補にしないのは、Windows 10 以降 NTFS の
    /// 最終アクセス日時更新が既定で無効で実質的に動かないため。
    /// </remarks>
    public static DateTimeOffset ResolveLastUsedAt(
        DateTimeOffset? shortcutModifiedAt,
        DateTimeOffset? linkAccessedAt,
        DateTimeOffset shortcutCreatedAt) =>
        shortcutModifiedAt ?? linkAccessedAt ?? shortcutCreatedAt;
}
