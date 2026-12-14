namespace Spellbook.Platform.Windows.Tests;

/// <summary>
/// 一時フォルダを Recent フォルダに見立てる。
/// </summary>
internal sealed class TestRecentFolder : IDisposable
{
    private TestRecentFolder(string path) => Path = path;

    public string Path { get; }

    public static TestRecentFolder Create()
    {
        var path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "spellbook-recent", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);

        return new TestRecentFolder(path);
    }

    /// <summary>コミット済みのフィクスチャをこのフォルダへ複製する。</summary>
    public string CopyFixture(string fixtureName, string? destinationName = null)
    {
        var source = System.IO.Path.Combine(FixtureDirectory, fixtureName + ".lnk");
        var destination = System.IO.Path.Combine(Path, (destinationName ?? fixtureName) + ".lnk");

        File.Copy(source, destination, overwrite: true);
        return destination;
    }

    /// <summary><c>.lnk</c> ではないファイルを置く。監視の拡張子判定を確かめるため。</summary>
    public string WriteFile(string fileName, string content = "not a shortcut")
    {
        var path = System.IO.Path.Combine(Path, fileName);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>壊れたバイト列を <c>.lnk</c> の名前で置く。</summary>
    public string WriteBrokenShortcut(string fileName)
    {
        var path = System.IO.Path.Combine(Path, fileName);
        File.WriteAllBytes(path, [0x00, 0x01, 0x02, 0x03]);
        return path;
    }

    /// <summary>リポジトリ内の <c>tests/data/shortcuts</c>。</summary>
    public static string FixtureDirectory
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null
                   && !File.Exists(System.IO.Path.Combine(directory.FullName, "Spellbook.sln")))
            {
                directory = directory.Parent;
            }

            return directory is null
                ? throw new InvalidOperationException("Spellbook.sln が見つからず、リポジトリのルートを特定できない。")
                : System.IO.Path.Combine(directory.FullName, "tests", "data", "shortcuts");
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
