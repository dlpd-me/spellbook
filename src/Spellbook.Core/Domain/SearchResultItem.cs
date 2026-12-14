namespace Spellbook.Core.Domain;

/// <summary>
/// 対象パス単位に集約した検索結果の 1 行。
/// </summary>
/// <remarks>
/// 集約は SQL の <c>GROUP BY target_path_key</c> で行う。表示に使う値は
/// グループ内で <c>MAX(last_used_at)</c> を持つ行から取る。
/// </remarks>
public sealed record SearchResultItem
{
    /// <summary>ページングのカーソルおよび集約キー。表示には使わない。</summary>
    public required string TargetPathKey { get; init; }

    /// <summary>表示に使う対象パス（原文）。</summary>
    public required string TargetPath { get; init; }

    public required string DisplayName { get; init; }

    public required TargetKind TargetKind { get; init; }

    public string Extension { get; init; } = string.Empty;

    public string IconSourcePath { get; init; } = string.Empty;

    public int IconIndex { get; init; }

    /// <summary>グループ内の最大値。並び順の第一キー。</summary>
    public required DateTimeOffset LastUsedAt { get; init; }

    /// <summary>集約されたレコード数。</summary>
    public required int SourceCount { get; init; }
}
