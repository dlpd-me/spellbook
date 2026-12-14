namespace Spellbook.Core.Tests;

/// <summary>テストからリポジトリ内のパスを解決する。</summary>
internal static class RepositoryPaths
{
    /// <summary><c>Spellbook.sln</c> があるディレクトリ。</summary>
    internal static string Root { get; } = FindRoot();

    /// <summary>テストが動いているビルド構成（<c>Debug</c> / <c>Release</c>）。</summary>
    internal static string Configuration { get; } = DetectConfiguration();

    internal static string TestData(params string[] parts) =>
        Path.Combine([Root, "tests", "data", .. parts]);

    /// <summary>
    /// <c>Spellbook.Core</c> のビルド成果物（テスト出力へコピーされたものではない方）。
    /// </summary>
    /// <remarks>
    /// カバレッジ計測時、coverlet はテスト出力ディレクトリのアセンブリを書き換えて
    /// 計測用のコードを注入する。メタデータを検査するテストはその影響を受けるため、
    /// 元のプロジェクト出力を直接読む。
    /// </remarks>
    internal static string CoreAssembly =>
        Path.Combine(Root, "src", "Spellbook.Core", "bin", Configuration, "net10.0", "Spellbook.Core.dll");

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Spellbook.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Spellbook.sln が見つからず、リポジトリのルートを特定できない。");
    }

    private static string DetectConfiguration()
    {
        // .../tests/Spellbook.Core.Tests/bin/<Configuration>/net10.0/
        var segments = AppContext.BaseDirectory
            .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);

        var binIndex = Array.LastIndexOf(segments, "bin");
        return binIndex >= 0 && binIndex + 1 < segments.Length ? segments[binIndex + 1] : "Debug";
    }
}
