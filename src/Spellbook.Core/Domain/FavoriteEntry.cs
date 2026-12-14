using Spellbook.Core.Text;

namespace Spellbook.Core.Domain;

/// <summary>
/// お気に入りの 1 件（<c>favorites</c> テーブル）。
/// </summary>
/// <remarks>
/// <para>
/// **<see cref="RecentEntry"/> とは別物。**表示名がファイル名から独立していて、同期が
/// 触ってはいけない。集約も無く（1 登録 1 行）、並びは利用者が決める。
/// </para>
/// <para>
/// **同じ <see cref="TargetPath"/> を持つ行が複数あってよい**。一意キーは
/// <see cref="Id"/> だけ。
/// </para>
/// </remarks>
public sealed record FavoriteEntry
{
    /// <summary>DB の <c>id</c>。未保存は 0。</summary>
    public long Id { get; init; }

    /// <summary>
    /// 利用者が付けた名前（必須）。
    /// </summary>
    /// <remarks>**ファイル名ではない**（要件）。名前を覚えていなくてもたどり着けるのが狙い。</remarks>
    public required string DisplayName { get; init; }

    /// <summary>正規化した表示名。絞り込みに使う。</summary>
    public required string DisplayNameKey { get; init; }

    public required string TargetPath { get; init; }

    /// <summary>正規化した対象パス。絞り込みに使う。</summary>
    public required string TargetPathKey { get; init; }

    public required TargetKind TargetKind { get; init; }

    /// <summary>タグ（原文）。表示に使う。</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>並び順。**値の連続性は保証しない。**</summary>
    public int SortOrder { get; init; }

    /// <summary>
    /// 前に開こうとして見つからなかったか。
    /// </summary>
    /// <remarks>
    /// **その場の判定ではない。**一覧の表示では存在確認をしない（要件の禁止事項）ので、
    /// この値は開く操作の結果から書き戻された記録。開けたら消える。
    /// </remarks>
    public bool IsMissing { get; init; }

    public bool IsFolder => TargetKind == TargetKind.Folder;

    /// <summary>
    /// 入力から正規化を済ませた 1 件を作る。
    /// </summary>
    /// <remarks>タグの重複除去と整形は <see cref="FavoriteTags"/> に任せる。</remarks>
    public static FavoriteEntry Create(
        string displayName,
        string targetPath,
        TargetKind targetKind,
        IEnumerable<string>? tags = null,
        int sortOrder = 0,
        long id = 0,
        bool isMissing = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        var name = displayName.Trim();
        var path = targetPath.Trim();

        return new FavoriteEntry
        {
            Id = id,
            DisplayName = name,
            DisplayNameKey = TextNormalizer.Normalize(name),
            TargetPath = path,
            TargetPathKey = TextNormalizer.NormalizePath(path),
            TargetKind = targetKind,
            Tags = [.. FavoriteTags.Unpack(FavoriteTags.Pack(tags).Display)],
            SortOrder = sortOrder,
            IsMissing = isMissing,
        };
    }
}
