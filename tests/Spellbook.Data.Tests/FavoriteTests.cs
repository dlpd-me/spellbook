using Microsoft.Data.Sqlite;
using Spellbook.Core.Domain;
using Spellbook.Data.Schema;
using Xunit;

namespace Spellbook.Data.Tests;

/// <summary>お気に入り（<c>favorites</c>）の結合テスト。</summary>
public sealed class FavoriteTests
{
    private static FavoriteEntry Entry(
        string displayName,
        string targetPath = @"C:\work\a.txt",
        TargetKind kind = TargetKind.File,
        params string[] tags) =>
        FavoriteEntry.Create(displayName, targetPath, kind, tags);

    private static async Task<string[]> NamesAsync(TestDatabase db) =>
        [.. (await db.Favorites.ListAsync()).Select(e => e.DisplayName)];

    // ---- 保存と読み出し ----

    [Fact]
    public async Task Add_AssignsAnIdAndAppendsToTheEnd()
    {
        await using var db = TestDatabase.CreateWithSchema();

        var first = await db.Favorites.AddAsync(Entry("A"));
        var second = await db.Favorites.AddAsync(Entry("B"));

        Assert.True(first.Id > 0);
        Assert.True(second.SortOrder > first.SortOrder);
        Assert.Equal(["A", "B"], await NamesAsync(db));
    }

    [Fact]
    public async Task Add_RoundTripsEveryColumn()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.Favorites.AddAsync(
            Entry("今期の予算", @"C:\work\経理\2026年度_予算.xlsx", TargetKind.File, "経理", "2026"));

        var stored = Assert.Single(await db.Favorites.ListAsync());

        Assert.Equal("今期の予算", stored.DisplayName);
        Assert.Equal(@"C:\work\経理\2026年度_予算.xlsx", stored.TargetPath);
        Assert.Equal(TargetKind.File, stored.TargetKind);
        Assert.Equal(["経理", "2026"], stored.Tags);
        Assert.False(stored.IsMissing);
    }

    [Fact]
    public async Task Add_AcceptsTheSamePathTwiceWithDifferentNames()
    {
        // **一意キーを置かない**。同じフォルダを別の名前で登録できる。
        await using var db = TestDatabase.CreateWithSchema();

        await db.Favorites.AddAsync(Entry("今期の予算", @"C:\work\keiri"));
        await db.Favorites.AddAsync(Entry("経理の共有先", @"C:\work\keiri"));

        Assert.Equal(["今期の予算", "経理の共有先"], await NamesAsync(db));
    }

    [Fact]
    public async Task Add_KeepsFolderKind()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.Favorites.AddAsync(Entry("作業フォルダ", @"C:\work", TargetKind.Folder));

        var stored = Assert.Single(await db.Favorites.ListAsync());
        Assert.True(stored.IsFolder);
    }

    [Fact]
    public async Task Count_ReflectsTheRows()
    {
        await using var db = TestDatabase.CreateWithSchema();
        Assert.Equal(0, await db.Favorites.CountAsync());

        await db.Favorites.AddAsync(Entry("A"));
        Assert.Equal(1, await db.Favorites.CountAsync());
    }

    // ---- 編集と削除 ----

    [Fact]
    public async Task Update_ChangesTheContentButNotTheOrder()
    {
        // **編集で並びが動くと、直した覚えのない場所へ移る。**
        await using var db = TestDatabase.CreateWithSchema();
        await db.Favorites.AddAsync(Entry("A"));
        var target = await db.Favorites.AddAsync(Entry("B"));
        await db.Favorites.AddAsync(Entry("C"));

        Assert.True(await db.Favorites.UpdateAsync(
            target with { DisplayName = "B'", Tags = ["会議"] }));

        var stored = await db.Favorites.ListAsync();
        Assert.Equal(["A", "B'", "C"], stored.Select(e => e.DisplayName));
        Assert.Equal(["会議"], stored[1].Tags);
    }

    [Fact]
    public async Task Update_OfAMissingIdDoesNothing()
    {
        await using var db = TestDatabase.CreateWithSchema();

        Assert.False(await db.Favorites.UpdateAsync(Entry("A") with { Id = 999 }));
    }

    [Fact]
    public async Task Remove_DropsTheRow()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var target = await db.Favorites.AddAsync(Entry("A"));
        await db.Favorites.AddAsync(Entry("B"));

        Assert.True(await db.Favorites.RemoveAsync(target.Id));
        Assert.Equal(["B"], await NamesAsync(db));

        // 2 回目は何も消さない。
        Assert.False(await db.Favorites.RemoveAsync(target.Id));
    }

    // ---- 並び替え ----

    [Fact]
    public async Task Move_SwapsWithTheNeighbour()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Favorites.AddAsync(Entry("A"));
        var b = await db.Favorites.AddAsync(Entry("B"));
        await db.Favorites.AddAsync(Entry("C"));

        Assert.True(await db.Favorites.MoveAsync(b.Id, -1));
        Assert.Equal(["B", "A", "C"], await NamesAsync(db));

        Assert.True(await db.Favorites.MoveAsync(b.Id, 1));
        Assert.Equal(["A", "B", "C"], await NamesAsync(db));
    }

    [Fact]
    public async Task Move_AtTheEdgeDoesNothing()
    {
        // 端では動かない。画面側はボタンを淡くする。
        await using var db = TestDatabase.CreateWithSchema();
        var first = await db.Favorites.AddAsync(Entry("A"));
        var last = await db.Favorites.AddAsync(Entry("B"));

        Assert.False(await db.Favorites.MoveAsync(first.Id, -1));
        Assert.False(await db.Favorites.MoveAsync(last.Id, 1));
        Assert.Equal(["A", "B"], await NamesAsync(db));
    }

    [Fact]
    public async Task Move_OfAMissingIdDoesNothing()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Favorites.AddAsync(Entry("A"));

        Assert.False(await db.Favorites.MoveAsync(999, -1));
    }

    [Fact]
    public async Task Move_WorksWhenSortOrdersCollide()
    {
        // **値の連続性を保証しない**ので、同じ値が並ぶことがある。
        // そのときも一覧の並び（sort_order, id）どおりに動くこと。
        await using var db = TestDatabase.CreateWithSchema();
        var a = await db.Favorites.AddAsync(Entry("A"));
        var b = await db.Favorites.AddAsync(Entry("B"));
        SetOrder(db, a.Id, 5);
        SetOrder(db, b.Id, 5);

        Assert.Equal(["A", "B"], await NamesAsync(db));
        Assert.True(await db.Favorites.MoveAsync(b.Id, -1));
        Assert.Equal(["B", "A"], await NamesAsync(db));
    }

    // ---- 見つからない記録----

    [Fact]
    public async Task SetMissing_TogglesTheRecord()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var target = await db.Favorites.AddAsync(Entry("A"));

        await db.Favorites.SetMissingAsync(target.Id, true);
        Assert.True((await db.Favorites.ListAsync())[0].IsMissing);

        // 開けたら消える。
        await db.Favorites.SetMissingAsync(target.Id, false);
        Assert.False((await db.Favorites.ListAsync())[0].IsMissing);
    }

    // ---- 入れ替え（CSV の読み込み）----

    [Fact]
    public async Task ReplaceAll_SwapsTheWholeListInOrder()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Favorites.AddAsync(Entry("古い"));

        await db.Favorites.ReplaceAllAsync([Entry("X"), Entry("Y"), Entry("Z")]);

        Assert.Equal(["X", "Y", "Z"], await NamesAsync(db));
    }

    [Fact]
    public async Task ReplaceAll_WithNothingEmptiesTheList()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Favorites.AddAsync(Entry("A"));

        await db.Favorites.ReplaceAllAsync([]);

        Assert.Empty(await db.Favorites.ListAsync());
    }

    // ---- タグの照合（SQL 側と C# 側の規則が一致していること）----

    [Fact]
    public async Task Tags_AreStoredWithSurroundingSeparators()
    {
        // **SQL から instr で当てられる形になっていること。**
        await using var db = TestDatabase.CreateWithSchema();
        await db.Favorites.AddAsync(Entry("A", @"C:\work\a.txt", TargetKind.File, "経理部"));

        Assert.Equal(0, CountByTag(db, "経理"));
        Assert.Equal(1, CountByTag(db, "経理部"));
    }

    [Fact]
    public async Task Tags_WithMetaCharactersAreMatchedLiterally()
    {
        // タグに `_` や `%` が入っても、メタ文字として効かない。
        await using var db = TestDatabase.CreateWithSchema();
        await db.Favorites.AddAsync(Entry("A", @"C:\work\a.txt", TargetKind.File, "a_b"));

        Assert.Equal(1, CountByTag(db, "a_b"));
        Assert.Equal(0, CountByTag(db, "axb"));
    }

    // ---- 移行----

    [Fact]
    public async Task Migration_FromVersion4_CreatesFavoritesOnly()
    {
        await using var database = TestDatabase.CreateEmpty();
        using var connection = database.Factory.CreateAndOpen();

        // 版 4 まで作る。
        Execute(connection, SchemaDefinition.CreateVersion1);
        Execute(connection, SchemaDefinition.CreateVersion2);
        Execute(connection, SchemaDefinition.CreateVersion3);
        Execute(connection, SchemaDefinition.CreateVersion4);
        Execute(connection, "PRAGMA user_version=4;");

        // 既存のテーブルへ 1 件入れておき、移行で触られないことを見る。
        Execute(
            connection,
            "INSERT INTO app_entries (parsing_key, parsing_name, display_name, display_name_key, last_synced_at) " +
            "VALUES ('k', 'n', 'd', 'dk', '2026-08-25T00:00:00+09:00');");

        var result = SchemaMigrator.Migrate(connection);

        Assert.Equal(SchemaMigrationOutcome.Migrated, result.Outcome);
        Assert.Equal(4, result.FromVersion);
        Assert.Equal(SchemaDefinition.CurrentVersion, result.ToVersion);
        Assert.Equal(SchemaDefinition.CurrentVersion, SchemaMigrator.ReadUserVersion(connection));

        Assert.Equal(0, Scalar(connection, "SELECT COUNT(*) FROM favorites;"));
        Assert.Equal(1, Scalar(connection, "SELECT COUNT(*) FROM app_entries;"));
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary><c>tags_key</c> を SQL 側の規則（<c>instr</c>）で数える。</summary>
    private static long CountByTag(TestDatabase db, string tag)
    {
        using var connection = db.Factory.CreateAndOpen();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM favorites WHERE instr(tags_key, $key) > 0;";
        command.Parameters.AddWithValue("$key", FavoriteTags.ToMatchKey(tag)!);

        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void SetOrder(TestDatabase db, long id, int order)
    {
        using var connection = db.Factory.CreateAndOpen();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE favorites SET sort_order = $order WHERE id = $id;";
        command.Parameters.AddWithValue("$order", order);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }
}
