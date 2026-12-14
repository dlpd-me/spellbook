using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Spellbook.Core.Domain;
using Spellbook.Core.Search;
using Xunit;

namespace Spellbook.Data.Tests;

/// <summary>
/// 検索経路がリンク先の存在確認をしないことの回帰テスト。
/// </summary>
/// <remarks>
/// 要件の禁止事項「DB に保持しているパスの存在確認を一括実行・全件走査してはいけない」を
/// 守り続けるためのもの。存在確認は「開く」対象 1 件に限られ、その判定は
/// <c>Spellbook.Platform.Windows</c> の責務。
/// </remarks>
public sealed class DataIsolationTests
{
    [Fact]
    public async Task Search_ReturnsEntriesWhoseTargetsDoNotExist()
    {
        // 存在しないパスばかりを入れても、そのまま検索結果に出ること。
        // 存在確認で絞り込んでいたらここで件数が減る。
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"Z:\存在しない\ドライブ\file.txt"),
            TestDatabase.Entry(@"\\unreachable-host\share\file.txt"),
            TestDatabase.Entry(@"C:\deleted\folder", kind: TargetKind.Folder),
        ]);

        var results = await db.Repository.SearchAsync(SearchQuery.Empty, null, 50);

        Assert.Equal(3, results.Count);
    }

    [Fact]
    public async Task Search_DoesNotTouchLinkState()
    {
        // link_state は「開く」操作の結果でのみ更新する。
        await using var db = TestDatabase.CreateWithSchema();
        var entry = TestDatabase.Entry(@"Z:\存在しない\file.txt");
        await db.Repository.UpsertAsync([entry]);

        await db.Repository.SearchAsync(SearchQuery.Empty, null, 50);

        var stored = await db.Repository.FindAsync(entry.ShortcutCreatedDate, entry.TargetPathKey);
        Assert.Equal(LinkState.Unknown, stored!.LinkState);
    }

    [Fact]
    public void DataAssembly_NeverCallsExistenceChecks()
    {
        // アセンブリのメタデータを直接読み、存在確認の API への参照が 1 件も無いことを確認する。
        // File.Move / Delete は破損時のリセットで必要なため禁止しない。
        var forbidden = ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "System.IO.File.Exists",
            "System.IO.Directory.Exists",
            "System.IO.FileInfo.Exists",
            "System.IO.DirectoryInfo.Exists",
            "System.IO.FileSystemInfo.Exists");

        var referenced = GetReferencedMembers(typeof(SqliteRecentEntryRepository).Assembly.Location);
        var violations = referenced.Intersect(forbidden).Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            violations.Length == 0,
            $"Spellbook.Data が存在確認の API を参照している: {string.Join(", ", violations)}");
    }

    /// <summary>アセンブリが参照しているメンバーを <c>名前空間.型.メンバー</c> の形で列挙する。</summary>
    private static ImmutableHashSet<string> GetReferencedMembers(string assemblyPath)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var peReader = new PEReader(stream);
        var metadata = peReader.GetMetadataReader();

        var builder = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (var handle in metadata.MemberReferences)
        {
            var member = metadata.GetMemberReference(handle);
            if (member.Parent.Kind != HandleKind.TypeReference)
            {
                continue;
            }

            var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
            var ns = metadata.GetString(type.Namespace);
            var typeName = metadata.GetString(type.Name);
            var memberName = metadata.GetString(member.Name);

            builder.Add(string.IsNullOrEmpty(ns)
                ? $"{typeName}.{memberName}"
                : $"{ns}.{typeName}.{memberName}");
        }

        return builder.ToImmutable();
    }
}
