using System.Diagnostics;
using Spellbook.Core.Domain;
using Spellbook.Platform.Windows.Shell;
using Xunit;

namespace Spellbook.Platform.Windows.Tests;

/// <summary>「開く」操作のテスト。</summary>
public sealed class ShellLauncherTests
{
    /// <summary>呼び出し回数を数える存在確認。要件の禁止事項を守っているかの検証に使う。</summary>
    private sealed class CountingProbe(ExistenceResult result) : ITargetExistenceProbe
    {
        public List<(string Path, TargetKind Kind)> Calls { get; } = [];

        public ExistenceResult Check(string targetPath, TargetKind kind)
        {
            Calls.Add((targetPath, kind));
            return result;
        }
    }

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

    /// <summary>登録された対象を覚えるだけの実装。**OS の履歴には触らない。**</summary>
    private sealed class RecordingRecentDocuments : IRecentDocumentRegistrar
    {
        public List<string> Registered { get; } = [];

        /// <summary>登録に失敗したことにする。</summary>
        public bool Fails { get; set; }

        public bool TryRegister(string targetPath)
        {
            if (Fails)
            {
                return false;
            }

            Registered.Add(targetPath);
            return true;
        }
    }

    // ---- 最近使った項目への登録----

    [Fact]
    public void Open_RegistersTheTargetInRecentDocuments()
    {
        // **`ShellExecute` では Windows の履歴に載らない**（シェルも開く先のアプリも
        // `SHAddToRecentDocs` を呼ばないことがある）。Spellbook が肩代わりする。
        var recent = new RecordingRecentDocuments();
        var launcher = new ShellLauncher(
            new CountingProbe(ExistenceResult.Exists), new RecordingStarter(), recentDocuments: recent);

        Assert.True(launcher.Open(@"C:\a\b.txt", TargetKind.File, OpenMode.DefaultApplication).Succeeded);

        Assert.Equal([@"C:\a\b.txt"], recent.Registered);
    }

    [Fact]
    public void Open_RegistersFoldersToo()
    {
        var recent = new RecordingRecentDocuments();
        var launcher = new ShellLauncher(
            new CountingProbe(ExistenceResult.Exists), new RecordingStarter(), recentDocuments: recent);

        launcher.Open(@"C:\work\doc", TargetKind.Folder, OpenMode.DefaultApplication);

        Assert.Equal([@"C:\work\doc"], recent.Registered);
    }

    [Fact]
    public void Open_DoesNotRegisterWhenOpeningTheParentFolder()
    {
        // **`Ctrl+Enter` は「置き場所を見る」操作**。開いたのは対象ではなく親で、
        // 親を履歴へ入れると使っていないフォルダが一覧の先頭へ並ぶ。
        var recent = new RecordingRecentDocuments();
        var launcher = new ShellLauncher(
            new CountingProbe(ExistenceResult.Exists), new RecordingStarter(), recentDocuments: recent);

        launcher.Open(@"C:\a\b.txt", TargetKind.File, OpenMode.ParentFolder);

        Assert.Empty(recent.Registered);
    }

    [Fact]
    public void Open_DoesNotRegisterWhenTheTargetIsMissing()
    {
        // 起動できなかった対象を履歴へ入れない。
        var recent = new RecordingRecentDocuments();
        var launcher = new ShellLauncher(
            new CountingProbe(ExistenceResult.Missing), new RecordingStarter(), recentDocuments: recent);

        Assert.False(launcher.Open(@"C:\a\b.txt", TargetKind.File, OpenMode.DefaultApplication).Succeeded);

        Assert.Empty(recent.Registered);
    }

    [Fact]
    public void Open_DoesNotRegisterWhenTheLaunchFails()
    {
        var recent = new RecordingRecentDocuments();
        var starter = new RecordingStarter { ThrowOnStart = new UnauthorizedAccessException() };
        var launcher = new ShellLauncher(
            new CountingProbe(ExistenceResult.Exists), starter, recentDocuments: recent);

        Assert.False(launcher.Open(@"C:\a\b.txt", TargetKind.File, OpenMode.DefaultApplication).Succeeded);

        Assert.Empty(recent.Registered);
    }

    [Fact]
    public void Open_SucceedsEvenIfRegistrationFails()
    {
        // **履歴に載らないのは不便だが、開けたことに変わりはない**。
        // ここで結果を差し替えると「開いたのに失敗と出る」ように見える。
        var recent = new RecordingRecentDocuments { Fails = true };
        var launcher = new ShellLauncher(
            new CountingProbe(ExistenceResult.Exists), new RecordingStarter(), recentDocuments: recent);

        Assert.True(launcher.Open(@"C:\a\b.txt", TargetKind.File, OpenMode.DefaultApplication).Succeeded);
    }

    [Fact]
    public void Open_WithoutARegistrarDoesNothing()
    {
        // 既定では登録しない。テストを実行した PC の Recent Files を汚さないため。
        var launcher = new ShellLauncher(new CountingProbe(ExistenceResult.Exists), new RecordingStarter());

        Assert.True(launcher.Open(@"C:\a\b.txt", TargetKind.File, OpenMode.DefaultApplication).Succeeded);
    }

    [Fact]
    public void Open_ChecksExactlyOneTarget()
    {
        // 要件の禁止事項。存在確認は「開く」対象 1 件に限る。
        var probe = new CountingProbe(ExistenceResult.Exists);
        var starter = new RecordingStarter();
        var launcher = new ShellLauncher(probe, starter);

        var result = launcher.Open(@"C:\a\b.txt", TargetKind.File, OpenMode.DefaultApplication);

        Assert.True(result.Succeeded);
        var call = Assert.Single(probe.Calls);
        Assert.Equal(@"C:\a\b.txt", call.Path);
        Assert.Equal(TargetKind.File, call.Kind);
    }

    [Fact]
    public void Open_ParentFolderChecksTheParentDirectoryOnly()
    {
        var probe = new CountingProbe(ExistenceResult.Exists);
        var launcher = new ShellLauncher(probe, new RecordingStarter());

        launcher.Open(@"C:\a\b\c.txt", TargetKind.File, OpenMode.ParentFolder);

        var call = Assert.Single(probe.Calls);
        Assert.Equal(@"C:\a\b", call.Path);
        Assert.Equal(TargetKind.Folder, call.Kind);
    }

    [Fact]
    public void Open_MissingTargetFailsWithNotFound()
    {
        var probe = new CountingProbe(ExistenceResult.Missing);
        var starter = new RecordingStarter();

        var result = new ShellLauncher(probe, starter).Open(@"C:\a\b.txt", TargetKind.File, OpenMode.DefaultApplication);

        Assert.False(result.Succeeded);
        Assert.Equal(LaunchFailureReason.NotFound, result.Reason);

        // 存在しないものを起動しにいかないこと。
        Assert.Empty(starter.Started);
    }

    [Fact]
    public void Open_TimeoutIsTreatedAsNetworkUnavailable()
    {
        // タイムアウトは「アクセスできません」として扱う。
        var probe = new CountingProbe(ExistenceResult.Inaccessible);

        var result = new ShellLauncher(probe, new RecordingStarter())
            .Open(@"\\host\share\b.txt", TargetKind.File, OpenMode.DefaultApplication);

        Assert.Equal(LaunchFailureReason.NetworkUnavailable, result.Reason);
    }

    [Fact]
    public void Open_UnreachableTargetDoesNotBecomeMissing()
    {
        // **要点。**共有フォルダへ届かなかっただけの対象を Missing にすると、
        // 同じ対象パスのレコードすべてが既定の一覧から消える。
        var probe = new CountingProbe(ExistenceResult.Inaccessible);

        var result = new ShellLauncher(probe, new RecordingStarter())
            .Open(@"\\host\share\b.txt", TargetKind.File, OpenMode.DefaultApplication);

        Assert.Null(ShellLauncher.ResolveLinkState(result));
    }

    [Fact]
    public void Open_AccessDeniedIsReportedAsSuchAndDoesNotBecomeMissing()
    {
        // 親をたどれなかった。対象があるかどうかは分かっていない。
        var starter = new RecordingStarter();
        var probe = new CountingProbe(ExistenceResult.AccessDenied);

        var result = new ShellLauncher(probe, starter)
            .Open(@"C:\denied\b.txt", TargetKind.File, OpenMode.DefaultApplication);

        Assert.Equal(LaunchFailureReason.AccessDenied, result.Reason);
        Assert.Null(ShellLauncher.ResolveLinkState(result));
        Assert.Empty(starter.Started);
    }

    [Fact]
    public void Open_UsesShellExecuteForDefaultApplication()
    {
        var starter = new RecordingStarter();

        new ShellLauncher(new CountingProbe(ExistenceResult.Exists), starter)
            .Open(@"C:\a\b.txt", TargetKind.File, OpenMode.DefaultApplication);

        var startInfo = Assert.Single(starter.Started);
        Assert.True(startInfo.UseShellExecute);
        Assert.Equal(@"C:\a\b.txt", startInfo.FileName);
    }

    [Fact]
    public void Open_ParentFolderBuildsSelectArgument()
    {
        // UseShellExecute = false、Arguments へ /select,"<path>" の形。
        var starter = new RecordingStarter();

        new ShellLauncher(new CountingProbe(ExistenceResult.Exists), starter)
            .Open(@"C:\a\b\c.txt", TargetKind.File, OpenMode.ParentFolder);

        var startInfo = Assert.Single(starter.Started);
        Assert.Equal("explorer.exe", startInfo.FileName);
        Assert.False(startInfo.UseShellExecute);
        Assert.Equal("/select,\"C:\\a\\b\\c.txt\"", startInfo.Arguments);

        // /select, の直後に空白を入れない。
        Assert.DoesNotContain("/select, ", startInfo.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_PathWithQuoteFallsBackToOpeningTheParentFolder()
    {
        // パスに " を含む場合は引数が壊れるため /select を諦める。
        var starter = new RecordingStarter();
        var path = "C:\\a\\we\"ird.txt";

        new ShellLauncher(new CountingProbe(ExistenceResult.Exists), starter)
            .Open(path, TargetKind.File, OpenMode.ParentFolder);

        var startInfo = Assert.Single(starter.Started);
        Assert.Equal(@"C:\a", startInfo.FileName);
        Assert.True(startInfo.UseShellExecute);
        Assert.Equal(string.Empty, startInfo.Arguments);
    }

    [Fact]
    public void Open_FolderWithDefaultApplicationOpensTheFolder()
    {
        var probe = new CountingProbe(ExistenceResult.Exists);
        var starter = new RecordingStarter();

        new ShellLauncher(probe, starter).Open(@"C:\a\folder", TargetKind.Folder, OpenMode.DefaultApplication);

        Assert.Equal(TargetKind.Folder, Assert.Single(probe.Calls).Kind);
        Assert.Equal(@"C:\a\folder", Assert.Single(starter.Started).FileName);
    }

    [Theory]
    [InlineData(1155, LaunchFailureReason.NoAssociation)]
    [InlineData(5, LaunchFailureReason.AccessDenied)]
    [InlineData(53, LaunchFailureReason.NetworkUnavailable)]
    [InlineData(2, LaunchFailureReason.LaunchFailed)]
    public void Open_ClassifiesWin32Failures(int nativeErrorCode, LaunchFailureReason expected)
    {
        var starter = new RecordingStarter
        {
            ThrowOnStart = new System.ComponentModel.Win32Exception(nativeErrorCode),
        };

        var result = new ShellLauncher(new CountingProbe(ExistenceResult.Exists), starter)
            .Open(@"C:\a\b.txt", TargetKind.File, OpenMode.DefaultApplication);

        Assert.False(result.Succeeded);
        Assert.Equal(expected, result.Reason);
        Assert.NotNull(result.Detail);
    }

    [Fact]
    public void Open_AccessDeniedIsClassified()
    {
        var starter = new RecordingStarter { ThrowOnStart = new UnauthorizedAccessException() };

        var result = new ShellLauncher(new CountingProbe(ExistenceResult.Exists), starter)
            .Open(@"C:\a\b.txt", TargetKind.File, OpenMode.DefaultApplication);

        Assert.Equal(LaunchFailureReason.AccessDenied, result.Reason);
    }

    [Theory]
    [InlineData(true, LinkState.Exists)]
    public void ResolveLinkState_SuccessBecomesExists(bool _, LinkState expected) =>
        Assert.Equal(expected, ShellLauncher.ResolveLinkState(OperationResult.Success()));

    [Fact]
    public void ResolveLinkState_NotFoundBecomesMissing() =>
        Assert.Equal(
            LinkState.Missing,
            ShellLauncher.ResolveLinkState(OperationResult.Failure(LaunchFailureReason.NotFound)));

    [Theory]
    [InlineData(LaunchFailureReason.AccessDenied)]
    [InlineData(LaunchFailureReason.NetworkUnavailable)]
    [InlineData(LaunchFailureReason.NoAssociation)]
    [InlineData(LaunchFailureReason.LaunchFailed)]
    public void ResolveLinkState_OtherFailuresDoNotUpdate(LaunchFailureReason reason)
    {
        // 存在の有無が判定できていないため link_state は触らない。
        // Missing にすると既定の検索から消えるので、
        // 経路が切れているだけの NetworkUnavailable で落とすと一時的な切断で対象を隠してしまう。
        Assert.Null(ShellLauncher.ResolveLinkState(OperationResult.Failure(reason)));
    }

    [Theory]
    [InlineData(@"C:\a\b\c.txt", @"C:\a\b")]
    [InlineData(@"C:\a\b\", @"C:\a")]
    [InlineData(@"\\server\share\dir\f.txt", @"\\server\share\dir")]
    [InlineData(@"C:\a.txt", @"C:")]
    public void GetParentDirectory_TrimsLastSegment(string path, string expected) =>
        Assert.Equal(expected, ShellLauncher.GetParentDirectory(path));
}

/// <summary>存在確認そのもののテスト。</summary>
public sealed class FileSystemExistenceProbeTests
{
    [Fact]
    public void ExistingFile_IsDetected()
    {
        using var folder = TestRecentFolder.Create();
        var path = folder.WriteFile("target.txt");
        using var probe = new FileSystemExistenceProbe();

        Assert.Equal(ExistenceResult.Exists, probe.Check(path, TargetKind.File));
    }

    [Fact]
    public void ExistingFolder_IsDetected()
    {
        using var folder = TestRecentFolder.Create();
        using var probe = new FileSystemExistenceProbe();

        Assert.Equal(ExistenceResult.Exists, probe.Check(folder.Path, TargetKind.Folder));
    }

    [Fact]
    public void MissingPath_IsDetected()
    {
        using var probe = new FileSystemExistenceProbe();
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.txt");

        Assert.Equal(ExistenceResult.Missing, probe.Check(path, TargetKind.File));
    }

    [Fact]
    public void FileCheckedAsFolder_IsMissing()
    {
        using var folder = TestRecentFolder.Create();
        var path = folder.WriteFile("target.txt");
        using var probe = new FileSystemExistenceProbe();

        Assert.Equal(ExistenceResult.Missing, probe.Check(path, TargetKind.Folder));
    }

    [Fact]
    public void Timeout_IsThreeSeconds() =>
        Assert.Equal(TimeSpan.FromSeconds(3), FileSystemExistenceProbe.Timeout);

    [Fact]
    public void ConcurrentChecks_AreSerialized()
    {
        using var folder = TestRecentFolder.Create();
        var path = folder.WriteFile("target.txt");
        using var probe = new FileSystemExistenceProbe();

        var results = new ExistenceResult[8];
        Parallel.For(0, results.Length, i => results[i] = probe.Check(path, TargetKind.File));

        Assert.All(results, r => Assert.Equal(ExistenceResult.Exists, r));
    }
}
