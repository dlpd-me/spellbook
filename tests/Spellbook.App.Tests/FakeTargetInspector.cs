using Spellbook.Core.Domain;
using Spellbook.Platform.Windows.Shell;

namespace Spellbook.App.Tests;

/// <summary>
/// 存在確認の回数と対象を数えるための実装。
/// </summary>
/// <remarks>
/// **確認は 1 件だけ**という制約を、呼び出し回数で確かめるために使う。
/// </remarks>
internal sealed class FakeTargetInspector : ITargetInspector
{
    public List<(string TargetPath, TargetKind Kind)> Calls { get; } = [];

    /// <summary>返す結果。既定は「あり・1234 バイト」。</summary>
    public TargetInspection Result { get; set; } = new(ExistenceResult.Exists, 1234);

    public TargetInspection Inspect(string targetPath, TargetKind kind)
    {
        Calls.Add((targetPath, kind));
        return Result;
    }
}
