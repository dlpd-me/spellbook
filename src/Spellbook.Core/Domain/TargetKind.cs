namespace Spellbook.Core.Domain;

/// <summary>
/// 対象の種別。数値は <c>recent_entries.target_kind</c> の格納値と一致させる。
/// </summary>
public enum TargetKind
{
    File = 0,
    Folder = 1,
}
