using System.Text;
using System.Text.Json;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>
/// 配布物に入れる Windows App SDK の使用許諾条件と第三者通知が、実際に参照している
/// パッケージの版と食い違っていないこと。
/// </summary>
/// <remarks>
/// <c>dist/WindowsAppSDK-LICENSE.txt</c> と <c>dist/WindowsAppSDK-NOTICE.txt</c> は、
/// 復元済みの <c>Microsoft.WindowsAppSDK</c> パッケージにある <c>license.txt</c> /
/// <c>NOTICE.txt</c> の写し。Windows App SDK の版を上げたのに写しを取り直さないと、
/// インストーラーの同意画面に古い版の条件が出る。ここで落として気づけるようにする。
/// パッケージの場所は、このテストプロジェクトの <c>project.assets.json</c> から引く
/// （CI の「Windows App Runtime を入れる」と同じ）。
/// </remarks>
public sealed class WindowsAppSdkTermsTests
{
    private const string PackageId = "Microsoft.WindowsAppSDK";

    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    private static readonly string Root = FindRoot();

    private static readonly (string Version, string Directory) Package = FindPackage();

    private static string LicenseUrl =>
        $"https://www.nuget.org/packages/{PackageId}/{Package.Version}/License";

    [Fact]
    public void LicenseFileIsPackageLicenseWithPreface()
    {
        var bundled = File.ReadAllBytes(Path.Combine(Root, "dist", "WindowsAppSDK-LICENSE.txt"));
        var original = File.ReadAllBytes(Path.Combine(Package.Directory, "license.txt"));

        // Inno Setup の同意画面は、BOM が無いと UTF-8 として読まない。
        Assert.True(bundled.AsSpan().StartsWith(Utf8Bom), "先頭に UTF-8 の BOM が無い。");

        // 原文は改変せずに末尾へそのまま置く。
        Assert.True(
            bundled.AsSpan().EndsWith(original),
            $"末尾が {PackageId} {Package.Version} の license.txt と一致しない。パッケージから取り直すこと。");

        var preface = Encoding.UTF8.GetString(bundled, Utf8Bom.Length, bundled.Length - Utf8Bom.Length - original.Length);
        Assert.Contains($"{PackageId} {Package.Version}", preface);
        Assert.Contains(LicenseUrl, preface);
    }

    [Fact]
    public void NoticeFileIsPackageNotice()
    {
        var bundled = File.ReadAllBytes(Path.Combine(Root, "dist", "WindowsAppSDK-NOTICE.txt"));
        var original = File.ReadAllBytes(Path.Combine(Package.Directory, "NOTICE.txt"));

        Assert.True(
            bundled.AsSpan().SequenceEqual(original),
            $"{PackageId} {Package.Version} の NOTICE.txt と一致しない。パッケージから取り直すこと。");
    }

    /// <summary>
    /// 発行物へバイナリを入れるサブパッケージが、メタパッケージと同じ条件で配られていること。
    /// </summary>
    /// <remarks>
    /// 自己完結の発行では、各サブパッケージの <c>runtimes-framework/win-*/native</c> と <c>lib</c> の
    /// DLL がそのまま発行フォルダへ入る（<c>Microsoft.WindowsAppSDK.Base</c> の
    /// <c>Microsoft.WindowsAppSDK.SelfContained.targets</c>）。条件はパッケージごとに付いており、
    /// <c>Microsoft.WindowsAppSDK.WinUI</c> 2.3.0（メタパッケージ 2.3.1 の依存）は
    /// Engineering Preview の条件だった。同意画面に出すメタパッケージの条件と食い違う版を
    /// 引いたら、ここで落とす。DLL を入れないパッケージ（<c>ML</c> は条件の文面が違う）は対象外。
    /// </remarks>
    [Fact]
    public void ComponentPackagesWithBinariesShareMetaPackageLicense()
    {
        var metaLicense = File.ReadAllBytes(Path.Combine(Package.Directory, "license.txt"));
        var checkedPackages = new List<string>();
        var mismatched = new List<string>();

        foreach (var (name, directory) in ComponentPackages())
        {
            if (!ShipsBinaries(directory))
            {
                continue;
            }

            checkedPackages.Add(name);
            var licensePath = Path.Combine(directory, "license.txt");
            if (!File.Exists(licensePath) || !File.ReadAllBytes(licensePath).AsSpan().SequenceEqual(metaLicense))
            {
                mismatched.Add(name);
            }
        }

        // WinUI が対象から漏れていたら、判定そのものが壊れている。
        Assert.Contains(checkedPackages, name => name.StartsWith(PackageId + ".WinUI/", StringComparison.OrdinalIgnoreCase));
        Assert.True(
            mismatched.Count == 0,
            $"メタパッケージ {PackageId} {Package.Version} と条件が違うサブパッケージ: {string.Join(", ", mismatched)}");
    }

    /// <summary>
    /// Windows ML の実行環境を、Spellbook.App の発行物へ入れていないこと。
    /// </summary>
    /// <remarks>
    /// <c>Microsoft.WindowsAppSDK.ML</c> は <c>Microsoft.Windows.AI.MachineLearning</c>
    /// （<c>onnxruntime.dll</c>・<c>DirectML.dll</c> ほか）を引き、そこには Windows App SDK とは別の
    /// 「Microsoft Windows ML Runtime」の使用許諾条件が付いている。同意画面に出すのは Windows App SDK の
    /// 条件だけなので、Spellbook は使わない Windows ML を配らない（<c>Spellbook.App.csproj</c> の
    /// <c>ExcludeAssets="all"</c>）。外し忘れると NuGet が実体を割り当て、ここで落ちる。
    /// 発行物そのものは CI の「成果物を検証」で確かめる。
    /// </remarks>
    [Theory]
    [InlineData("Microsoft.Windows.AI.MachineLearning")]
    [InlineData("System.Numerics.Tensors")]
    public void AppDoesNotShipWindowsMachineLearning(string packageId)
    {
        using var assets = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(Root, "src", "Spellbook.App", "obj", "project.assets.json")));

        var shipped = new List<string>();
        var found = false;
        foreach (var target in assets.RootElement.GetProperty("targets").EnumerateObject())
        {
            foreach (var library in target.Value.EnumerateObject())
            {
                if (!library.Name.StartsWith(packageId + "/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                found = true;
                foreach (var group in new[] { "runtime", "native", "runtimeTargets" })
                {
                    if (!library.Value.TryGetProperty(group, out var files))
                    {
                        continue;
                    }

                    shipped.AddRange(files.EnumerateObject()
                        .Select(file => file.Name)
                        .Where(name => !name.EndsWith("/_._", StringComparison.Ordinal))
                        .Select(name => $"{target.Name} {library.Name} {name}"));
                }
            }
        }

        // 依存から外れたら、この確認そのものが要らなくなっている（csproj と Directory.Packages.props の行も外す）。
        Assert.True(found, $"{packageId} が Spellbook.App の依存に無い。");
        Assert.True(shipped.Count == 0, $"発行物に入る: {string.Join(", ", shipped)}");
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("dist/README.txt")]
    [InlineData("dist/THIRD-PARTY-NOTICES.txt")]
    public void DocumentsLinkToTermsOfReferencedVersion(string relativePath)
    {
        var text = File.ReadAllText(Path.Combine(Root, relativePath));

        Assert.Contains(LicenseUrl, text);
    }

    private static bool ShipsBinaries(string packageDirectory)
    {
        foreach (var folder in new[] { "runtimes-framework", "lib" })
        {
            var path = Path.Combine(packageDirectory, folder);
            if (Directory.Exists(path) && Directory.EnumerateFiles(path, "*.dll", SearchOption.AllDirectories).Any())
            {
                return true;
            }
        }

        return false;
    }

    private static List<(string Name, string Directory)> ComponentPackages()
    {
        using var assets = ReadAssets();
        var packageFolder = PackageFolder(assets);

        return assets.RootElement.GetProperty("libraries")
            .EnumerateObject()
            .Where(library => library.Name.StartsWith(PackageId + ".", StringComparison.OrdinalIgnoreCase))
            .Select(library => (library.Name, Path.Combine(packageFolder, library.Value.GetProperty("path").GetString()!)))
            .ToList();
    }

    private static JsonDocument ReadAssets() =>
        JsonDocument.Parse(File.ReadAllText(
            Path.Combine(Root, "tests", "Spellbook.App.Tests", "obj", "project.assets.json")));

    private static string PackageFolder(JsonDocument assets) =>
        assets.RootElement.GetProperty("packageFolders").EnumerateObject().First().Name;

    /// <summary>
    /// ランタイム非同梱版（Lite）が取得・案内する Windows App Runtime の版が、参照しているパッケージと同じこと。
    /// </summary>
    /// <remarks>
    /// Bootstrap は、ビルドに使った版以上のランタイムを求める。インストーラーが古い版を入れると、
    /// 導入に成功しても起動しない。版を上げたら <c>Spellbook.iss</c> の SHA-256 も取り直す。
    /// </remarks>
    [Fact]
    public void LiteUsesSameRuntimeVersion()
    {
        var installer = File.ReadAllText(Path.Combine(Root, "installer", "Spellbook.iss"));
        Assert.Contains($"#define RuntimeVersion \"{Package.Version}\"", installer);

        var majorMinor = Package.Version[..Package.Version.LastIndexOf('.')];
        var readme = File.ReadAllText(Path.Combine(Root, "dist", "README-Lite.txt"));
        Assert.Contains($"Windows App Runtime {Package.Version} 以降", readme);
        foreach (var arch in new[] { "x64", "arm64" })
        {
            Assert.Contains(
                $"https://aka.ms/windowsappsdk/{majorMinor}/{Package.Version}/windowsappruntimeinstall-{arch}.exe",
                readme);
        }
    }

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

    private static (string Version, string Directory) FindPackage()
    {
        using var assets = ReadAssets();

        var libraries = assets.RootElement.GetProperty("libraries")
            .EnumerateObject()
            .Where(library => library.Name.StartsWith(PackageId + "/", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var library = Assert.Single(libraries);
        var version = library.Name[(PackageId.Length + 1)..];
        var packagePath = library.Value.GetProperty("path").GetString()
            ?? throw new InvalidOperationException($"{library.Name} の path が無い。");

        return (version, Path.Combine(PackageFolder(assets), packagePath));
    }
}
