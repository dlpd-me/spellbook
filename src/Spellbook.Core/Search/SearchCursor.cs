namespace Spellbook.Core.Search;

/// <summary>
/// キーセットページングのカーソル。直前ページ末尾の並び順キーを保持する。
/// </summary>
/// <param name="LastUsedAt">直前ページ末尾の <c>MAX(last_used_at)</c>。</param>
/// <param name="TargetPathKey">同値のときの第二キー。</param>
public sealed record SearchCursor(DateTimeOffset LastUsedAt, string TargetPathKey);
