namespace Spellbook.Core.Domain;

/// <summary>
/// 詳細パネルが表示する 1 対象分の情報。
/// </summary>
/// <remarks>
/// <para>
/// 一覧は同じ対象パスを 1 行へ集約する。ここではその内訳も持つ。
/// </para>
/// <para>
/// **存在確認とサイズは含まない。**それらはファイルシステムを見て得る値で、
/// Core はファイルへ触れない。パネルを開いた時点の確認は
/// <c>Spellbook.Platform.Windows</c> が行い、表示側で突き合わせる。
/// </para>
/// </remarks>
public sealed record TargetDetail
{
    /// <summary>
    /// 表示に使うレコード。集約したうちで <c>last_used_at</c> が最大のもの。
    /// </summary>
    /// <remarks>一覧の 1 行が表示に使う行と同じものを選ぶ。値が食い違うと利用者が混乱する。</remarks>
    public required RecentEntry Latest { get; init; }

    /// <summary>
    /// 同じ対象パスを指すショートカット。新しい順。<see cref="ShortcutLimit"/> 件まで。
    /// </summary>
    public required IReadOnlyList<RecentEntry> RecentShortcuts { get; init; }

    /// <summary>同じ対象パスを指すショートカットの総数。</summary>
    public required int TotalShortcutCount { get; init; }

    /// <summary>同じ対象パスを指すショートカットのうち、最も古い最終使用日時。</summary>
    public required DateTimeOffset OldestUsedAt { get; init; }

    /// <summary>
    /// <see cref="RecentShortcuts"/> に載せる上限。
    /// </summary>
    /// <remarks>
    /// 一意キーが「<c>.lnk</c> の作成日 + 対象パス」なので、同じ対象パスは 1 日 1 件ずつ増える。
    /// 毎日使うファイルは年 365 件に育ち、`.lnk` が消えてもレコードは残る。全件並べても
    /// スクロールが伸びるだけなので、最新の数件と総数・最古の日時にまとめる。
    /// </remarks>
    public const int ShortcutLimit = 10;

    /// <summary>上限を超えて省いた件数。0 なら全件出ている。</summary>
    public int HiddenShortcutCount => Math.Max(0, TotalShortcutCount - RecentShortcuts.Count);
}
