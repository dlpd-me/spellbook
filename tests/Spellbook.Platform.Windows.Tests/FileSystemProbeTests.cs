using Spellbook.Core.Domain;
using Spellbook.Platform.Windows.Shell;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>
/// 存在確認の判定。
/// </summary>
/// <remarks>
/// <para>
/// **切断された共有フォルダは用意できない。**代わりに <c>GetFileAttributesW</c> が返す
/// エラーコードの写し方（<see cref="FileSystemProbe.Classify"/>）を直に確かめる。
/// ネットワークが切れたときに実際どのコードが返るかは、ここでは確かめない。
/// </para>
/// <para>
/// <see cref="FileSystemProbe.Check"/> のほうは、ローカルで成立する条件
/// （在る・無い・種別違い）だけを見る。
/// </para>
/// </remarks>
public sealed class FileSystemProbeTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "spellbook-probe-" + Guid.NewGuid().ToString("N"));

    public FileSystemProbeTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 消せなくてもテストの結果には関わらない。
        }
    }

    // ---- 判定の写し方----

    [Theory]
    [InlineData(2)]    // ERROR_FILE_NOT_FOUND
    [InlineData(3)]    // ERROR_PATH_NOT_FOUND
    [InlineData(123)]  // ERROR_INVALID_NAME
    [InlineData(161)]  // ERROR_BAD_PATHNAME
    [InlineData(267)]  // ERROR_DIRECTORY
    public void TreatsOnlyDefiniteErrorsAsMissing(int error) =>
        Assert.Equal(ExistenceResult.Missing, FileSystemProbe.Classify(error));

    [Theory]
    [InlineData(53)]    // ERROR_BAD_NETPATH。**共有フォルダへ届かない典型**
    [InlineData(51)]    // ERROR_REM_NOT_LIST
    [InlineData(59)]    // ERROR_UNEXP_NET_ERR
    [InlineData(64)]    // ERROR_NETNAME_DELETED
    [InlineData(67)]    // ERROR_BAD_NET_NAME
    [InlineData(121)]   // ERROR_SEM_TIMEOUT
    [InlineData(1222)]  // ERROR_NO_NETWORK
    [InlineData(1231)]  // ERROR_NETWORK_UNREACHABLE
    [InlineData(1326)]  // ERROR_LOGON_FAILURE
    [InlineData(2250)]  // ERROR_NOT_CONNECTED
    public void DoesNotDecideForNetworkErrors(int error) =>
        Assert.Equal(ExistenceResult.Inaccessible, FileSystemProbe.Classify(error));

    [Fact]
    public void SeparatesAccessDeniedFromNetworkErrors() =>
        // 理由が違えば出す文言も違う。link_state を触らない点は同じ。
        Assert.Equal(ExistenceResult.AccessDenied, FileSystemProbe.Classify(5));

    [Fact]
    public void DoesNotDecideForUnknownErrors() =>
        // **知らないコードを Missing にしない。**意味を確かめるまでは判定を保留する。
        Assert.Equal(ExistenceResult.Inaccessible, FileSystemProbe.Classify(9999));

    // ---- ローカルで成立する条件 ----

    [Fact]
    public void FindsAnExistingFile()
    {
        var path = Path.Combine(_root, "a.txt");
        File.WriteAllText(path, "x");

        Assert.Equal(ExistenceResult.Exists, FileSystemProbe.Check(path, TargetKind.File));
    }

    [Fact]
    public void FindsAnExistingFolder() =>
        Assert.Equal(ExistenceResult.Exists, FileSystemProbe.Check(_root, TargetKind.Folder));

    [Fact]
    public void ReportsMissingForAPathThatIsNotThere() =>
        Assert.Equal(
            ExistenceResult.Missing,
            FileSystemProbe.Check(Path.Combine(_root, "no-such-file.txt"), TargetKind.File));

    [Fact]
    public void ReportsMissingWhenTheKindDiffers()
    {
        // 在るには在るが、記録している種別と違う。元の実装（File.Exists）と同じ扱い。
        var path = Path.Combine(_root, "child");
        Directory.CreateDirectory(path);

        Assert.Equal(ExistenceResult.Missing, FileSystemProbe.Check(path, TargetKind.File));
    }
}
