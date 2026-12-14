using System.ComponentModel;
using System.Diagnostics;
using Spellbook.Platform.Windows.Apps;
using Spellbook.Platform.Windows.Shell;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>アプリの起動（要件「アプリランチャー」）。</summary>
public sealed class AppLauncherTests
{
    private sealed class RecordingStarter : IProcessStarter
    {
        public List<ProcessStartInfo> Started { get; } = [];

        public Exception? ThrowOnStart { get; set; }

        public void Start(ProcessStartInfo startInfo)
        {
            Started.Add(startInfo);

            if (ThrowOnStart is not null)
            {
                throw ThrowOnStart;
            }
        }
    }

    /// <summary>
    /// 起動は解析名で行う。実体のパスは持たない項目があるので使えない。
    /// </summary>
    [Theory]
    [InlineData(@"C:\Apps\Foo.exe")]
    [InlineData("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App")]
    [InlineData("JR.InnoSetup.IDE.6")]
    [InlineData("Chrome")]
    public void Launch_UsesTheAppsFolderNamespace(string parsingName)
    {
        var starter = new RecordingStarter();
        var launcher = new AppLauncher(starter);

        Assert.True(launcher.Launch(parsingName).Succeeded);

        var info = Assert.Single(starter.Started);
        Assert.Equal($@"shell:AppsFolder\{parsingName}", info.FileName);
    }

    /// <summary>
    /// <c>shell:AppsFolder\…</c> は Shell の名前空間で、<c>CreateProcess</c> では解決できない。
    /// </summary>
    [Fact]
    public void Launch_RequiresShellExecute()
    {
        var starter = new RecordingStarter();

        new AppLauncher(starter).Launch("Chrome");

        Assert.True(Assert.Single(starter.Started).UseShellExecute);
    }

    /// <summary>関連付けなし（1155）は Recent Files 側と同じ分類にそろえる。</summary>
    [Fact]
    public void Launch_MapsNoAssociation()
    {
        var starter = new RecordingStarter { ThrowOnStart = new Win32Exception(1155) };

        var result = new AppLauncher(starter).Launch("Chrome");

        Assert.False(result.Succeeded);
        Assert.Equal(LaunchFailureReason.NoAssociation, result.Reason);
    }

    [Fact]
    public void Launch_MapsOtherFailures()
    {
        var starter = new RecordingStarter { ThrowOnStart = new Win32Exception(2) };

        var result = new AppLauncher(starter).Launch("Chrome");

        Assert.False(result.Succeeded);
        Assert.Equal(LaunchFailureReason.LaunchFailed, result.Reason);
    }

    /// <summary>例外を投げ返さない。</summary>
    [Fact]
    public void Launch_DoesNotThrowOnUnexpectedErrors()
    {
        var starter = new RecordingStarter { ThrowOnStart = new InvalidOperationException("想定外") };

        var result = new AppLauncher(starter).Launch("Chrome");

        Assert.False(result.Succeeded);
        Assert.Equal(LaunchFailureReason.LaunchFailed, result.Reason);
    }

    // ---- 解析名の形の判定----

    /// <summary>実測ではパスの形は少数派（208 件中 11 件）。実在するかは確かめない。</summary>
    [Theory]
    [InlineData(@"C:\Apps\Foo.exe", true)]
    [InlineData(@"c:/apps/foo.exe", true)]
    [InlineData(@"\\server\share\foo.exe", true)]
    [InlineData(@"Z:\存在しないドライブ\foo.exe", true)]
    [InlineData("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", false)]
    [InlineData("JR.InnoSetup.IDE.6", false)]
    [InlineData("Chrome", false)]
    [InlineData("https://gitforwindows.org/faq", false)]
    [InlineData("", false)]
    [InlineData(@"C:", false)]
    public void LooksLikePath_ClassifiesByShapeOnly(string parsingName, bool expected) =>
        Assert.Equal(expected, ShellAppFolderScanner.LooksLikePath(parsingName));
}
