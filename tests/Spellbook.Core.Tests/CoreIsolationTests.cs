using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Xunit;

namespace Spellbook.Core.Tests;

/// <summary>
/// <c>Spellbook.Core</c> がファイルシステム API を一切参照しないことの回帰テスト。
/// </summary>
/// <remarks>
/// <para>
/// I/O 抽象を差し替えて呼び出し回数を数える代わりに、**アセンブリのメタデータを直接読んで
/// 禁止した型への参照が 1 件も無いこと**を確認する。差し替え忘れた経路も含めて漏れなく検出できる。
/// </para>
/// <para>
/// <c>ShellLinkReader</c> はバイト列だけを受け取り、ファイルを開く責務は
/// <c>Spellbook.Platform.Windows</c> の <c>RecentFolderScanner</c> にある。
/// </para>
/// </remarks>
public sealed class CoreIsolationTests
{
    /// <summary>
    /// Core から参照してはいけない型。ファイルシステムとネットワークの入口をすべて挙げる。
    /// </summary>
    private static readonly ImmutableHashSet<string> ForbiddenTypes =
    [
        "System.IO.File",
        "System.IO.FileInfo",
        "System.IO.FileStream",
        "System.IO.FileSystemInfo",
        "System.IO.FileSystemWatcher",
        "System.IO.Directory",
        "System.IO.DirectoryInfo",
        "System.IO.DriveInfo",
        "System.IO.Path",
        "System.IO.StreamReader",
        "System.IO.StreamWriter",
        "System.Net.Http.HttpClient",
        "System.Net.Sockets.Socket",
        "System.Diagnostics.Process",
        "Microsoft.Win32.Registry",
    ];

    [Fact]
    public void CoreAssembly_DoesNotReferenceFileSystemOrNetworkTypes()
    {
        var assemblyPath = RepositoryPaths.CoreAssembly;
        Assert.True(File.Exists(assemblyPath), $"検査対象が見つからない: {assemblyPath}");

        var referenced = GetReferencedTypeNames(assemblyPath);

        var violations = referenced.Intersect(ForbiddenTypes).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            violations.Length == 0,
            $"Spellbook.Core が禁止された型を参照している: {string.Join(", ", violations)}");
    }

    [Fact]
    public void ShellLinkReader_TakesBytesOnly()
    {
        // パスを受け取るオーバーロードを足すと、この層でファイルを開けてしまう。
        var parameterTypes = typeof(Core.ShellLinks.ShellLinkReader)
            .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .SelectMany(m => m.GetParameters())
            .Select(p => p.ParameterType)
            .Distinct();

        Assert.All(parameterTypes, type =>
            Assert.True(
                type == typeof(ReadOnlySpan<byte>) || type == typeof(System.Text.Encoding),
                $"想定外の引数型: {type}"));
    }

    /// <summary>アセンブリが参照している型の完全名を列挙する。</summary>
    private static ImmutableHashSet<string> GetReferencedTypeNames(string assemblyPath)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var peReader = new PEReader(stream);
        var metadata = peReader.GetMetadataReader();

        var builder = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (var handle in metadata.TypeReferences)
        {
            var typeReference = metadata.GetTypeReference(handle);
            var ns = metadata.GetString(typeReference.Namespace);
            var name = metadata.GetString(typeReference.Name);

            builder.Add(string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}");
        }

        return builder.ToImmutable();
    }
}
