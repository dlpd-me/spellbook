using Microsoft.Data.Sqlite;
using Spellbook.Core.Domain;
using Spellbook.Core.Search;
using Spellbook.Core.Text;
using Xunit;

namespace Spellbook.Data.Tests;

/// <summary>
/// 非表示（<c>hidden_rules</c> と <c>target_visible</c>）の結合テスト。
/// </summary>
public sealed class HiddenRuleTests
{
    private const string Temp = @"C:\temp";
    private const string TempFile = @"C:\temp\a.txt";
    private const string TempDeep = @"C:\temp\sub\deep.txt";
    private const string Sibling = @"C:\temporary\b.txt";
    private const string Elsewhere = @"C:\other\c.txt";

    private static async Task SeedAsync(TestDatabase db, params string[] paths) =>
        await db.Repository.UpsertAsync([.. paths.Select(p => TestDatabase.Entry(p))]);

    private static async Task<string[]> SearchPathsAsync(TestDatabase db, VisibilityFilter visibility)
    {
        var query = SearchQuery.Empty with { Visibility = visibility };
        var items = await db.Repository.SearchAsync(query, null, 50);
        return [.. items.Select(i => i.TargetPath).Order(StringComparer.Ordinal)];
    }

    private static int ReadVisible(TestDatabase db, string targetPath)
    {
        using var connection = db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT target_visible FROM recent_entries WHERE target_path_key = $key;";
        command.Parameters.AddWithValue("$key", TextNormalizer.NormalizePath(targetPath));
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    // ---- 追加 ----

    [Fact]
    public async Task Add_Exact_HidesOnlyThatTarget()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await SeedAsync(db, TempFile, TempDeep, Elsewhere);

        await db.HiddenRules.AddAsync(TempFile, HiddenScope.Exact);

        Assert.Equal(0, ReadVisible(db, TempFile));
        Assert.Equal(1, ReadVisible(db, TempDeep));
        Assert.Equal(1, ReadVisible(db, Elsewhere));
    }

    /// <summary>同じ対象パスのレコードは日付違いで複数ある。すべてに及ぼす。</summary>
    [Fact]
    public async Task Add_Exact_AppliesToEveryRecordWithTheSamePath()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(TempFile, shortcutCreatedAt: TestDatabase.BaseTime),
            TestDatabase.Entry(TempFile, shortcutCreatedAt: TestDatabase.BaseTime.AddDays(-1)),
            TestDatabase.Entry(TempFile, shortcutCreatedAt: TestDatabase.BaseTime.AddDays(-2)),
        ]);

        await db.HiddenRules.AddAsync(TempFile, HiddenScope.Exact);

        using var connection = db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM recent_entries WHERE target_visible = 1;";
        Assert.Equal(0L, Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Add_Subtree_HidesItselfAndDescendantsOnly()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await SeedAsync(db, Temp, TempFile, TempDeep, Sibling, Elsewhere);

        await db.HiddenRules.AddAsync(Temp, HiddenScope.Subtree);

        Assert.Equal(0, ReadVisible(db, Temp));
        Assert.Equal(0, ReadVisible(db, TempFile));
        Assert.Equal(0, ReadVisible(db, TempDeep));

        // 名前の頭が同じだけのフォルダには及ばない。
        Assert.Equal(1, ReadVisible(db, Sibling));
        Assert.Equal(1, ReadVisible(db, Elsewhere));
    }

    /// <summary>`LIKE` で当てると `_` が任意の 1 文字として効いてしまう。</summary>
    [Fact]
    public async Task Add_Subtree_TreatsUnderscoreAsLiteral()
    {
        const string Underscore = @"C:\my_folder\a.txt";
        const string Other = @"C:\myXfolder\a.txt";

        await using var db = TestDatabase.CreateWithSchema();
        await SeedAsync(db, Underscore, Other);

        await db.HiddenRules.AddAsync(@"C:\my_folder", HiddenScope.Subtree);

        Assert.Equal(0, ReadVisible(db, Underscore));
        Assert.Equal(1, ReadVisible(db, Other));
    }

    [Fact]
    public async Task Add_IsIdempotent()
    {
        await using var db = TestDatabase.CreateWithSchema();

        var first = await db.HiddenRules.AddAsync(Temp, HiddenScope.Subtree);
        var second = await db.HiddenRules.AddAsync(Temp, HiddenScope.Subtree);

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, await db.HiddenRules.CountAsync());
    }

    [Fact]
    public async Task Add_AllowsBothScopesForTheSamePath()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.HiddenRules.AddAsync(Temp, HiddenScope.Exact);
        await db.HiddenRules.AddAsync(Temp, HiddenScope.Subtree);

        Assert.Equal(2, await db.HiddenRules.CountAsync());
    }

    // ---- 解除 ----

    [Fact]
    public async Task Remove_RestoresVisibility()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await SeedAsync(db, TempFile);

        var rule = await db.HiddenRules.AddAsync(Temp, HiddenScope.Subtree);
        Assert.Equal(0, ReadVisible(db, TempFile));

        Assert.True(await db.HiddenRules.RemoveAsync(rule.Id));
        Assert.Equal(1, ReadVisible(db, TempFile));
    }

    /// <summary>
    /// ファイル指定とフォルダ配下指定は重なり得る。片方を消しても、もう片方が残っていれば隠れたまま。
    /// </summary>
    [Fact]
    public async Task Remove_KeepsRowsCoveredByAnotherRule()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await SeedAsync(db, TempFile, TempDeep);

        var subtree = await db.HiddenRules.AddAsync(Temp, HiddenScope.Subtree);
        await db.HiddenRules.AddAsync(TempFile, HiddenScope.Exact);

        Assert.True(await db.HiddenRules.RemoveAsync(subtree.Id));

        // ファイル指定が残っているので隠れたまま。
        Assert.Equal(0, ReadVisible(db, TempFile));

        // 配下の別ファイルは指定が無くなったので戻る。
        Assert.Equal(1, ReadVisible(db, TempDeep));
    }

    [Fact]
    public async Task Remove_ReturnsFalseForUnknownId()
    {
        await using var db = TestDatabase.CreateWithSchema();
        Assert.False(await db.HiddenRules.RemoveAsync(12345));
    }

    // ---- 同期・インポートとの関係 ----

    /// <summary>
    /// 要。指定より後に同期で現れたレコードにも及ばないと、隠したフォルダに
    /// 新しいファイルが入るたびに一覧へ出てくる。
    /// </summary>
    [Fact]
    public async Task Upsert_AppliesExistingRuleToNewlyArrivedRecords()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.HiddenRules.AddAsync(Temp, HiddenScope.Subtree);
        await SeedAsync(db, @"C:\temp\新規.txt");

        Assert.Equal(0, ReadVisible(db, @"C:\temp\新規.txt"));
    }

    /// <summary>既存行の同期で塗り直しが巻き戻らない。</summary>
    [Fact]
    public async Task Upsert_DoesNotResetVisibilityOfExistingRows()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await SeedAsync(db, TempFile);
        await db.HiddenRules.AddAsync(TempFile, HiddenScope.Exact);

        await db.Repository.UpsertAsync(
            [TestDatabase.Entry(TempFile, lastUsedAt: TestDatabase.BaseTime.AddHours(1))]);

        Assert.Equal(0, ReadVisible(db, TempFile));
    }

    // ---- 検索 ----

    [Fact]
    public async Task Search_ExcludesHiddenByDefault()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await SeedAsync(db, TempFile, Elsewhere);
        await db.HiddenRules.AddAsync(TempFile, HiddenScope.Exact);

        Assert.Equal([Elsewhere], await SearchPathsAsync(db, VisibilityFilter.VisibleOnly));
    }

    [Fact]
    public async Task Search_RevealReturnsHiddenOnly()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await SeedAsync(db, TempFile, Elsewhere);
        await db.HiddenRules.AddAsync(TempFile, HiddenScope.Exact);

        Assert.Equal([TempFile], await SearchPathsAsync(db, VisibilityFilter.HiddenOnly));
    }

    [Fact]
    public async Task Search_AllReturnsBoth()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await SeedAsync(db, TempFile, Elsewhere);
        await db.HiddenRules.AddAsync(TempFile, HiddenScope.Exact);

        Assert.Equal([Elsewhere, TempFile], await SearchPathsAsync(db, VisibilityFilter.All));
    }

    /// <summary>非表示と存在状態は独立した軸で、併用できる。</summary>
    [Fact]
    public async Task Search_RevealCombinesWithMissing()
    {
        const string HiddenMissing = @"C:\temp\gone.txt";

        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(HiddenMissing, linkState: LinkState.Missing),
            TestDatabase.Entry(TempFile),
            TestDatabase.Entry(Elsewhere, linkState: LinkState.Missing),
        ]);
        await db.HiddenRules.AddAsync(Temp, HiddenScope.Subtree);

        var query = SearchQuery.Empty with
        {
            Visibility = VisibilityFilter.HiddenOnly,
            LinkState = LinkStateFilter.MissingOnly,
        };
        var items = await db.Repository.SearchAsync(query, null, 50);

        // 隠れていて、かつ消えているものだけ。
        Assert.Equal([HiddenMissing], items.Select(i => i.TargetPath));
    }

    /// <summary>
    /// 絞り込みを足しても、集約後の表示名が最新行の値のまま（ベアカラムの保証）。
    /// </summary>
    [Fact]
    public async Task Search_KeepsBareColumnGuaranteeWithVisibilityFilter()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(TempFile, lastUsedAt: TestDatabase.BaseTime, displayName: "古い"),
            TestDatabase.Entry(
                TempFile,
                lastUsedAt: TestDatabase.BaseTime.AddDays(1),
                shortcutCreatedAt: TestDatabase.BaseTime.AddDays(1),
                displayName: "新しい"),
        ]);

        var items = await db.Repository.SearchAsync(SearchQuery.Empty, null, 10);

        Assert.Equal("新しい", Assert.Single(items).DisplayName);
    }

    // ---- 一覧 ----

    /// <summary>並びは指定した日の降順、同日は `path_key` の昇順。</summary>
    [Fact]
    public async Task List_OrdersByCreatedAtDescendingThenPathKey()
    {
        await using var db = TestDatabase.CreateWithSchema();

        var clock = new FakeClock(TestDatabase.BaseTime);
        var repository = new SqliteHiddenRuleRepository(db.Factory, db.WriteQueue, clock);

        await repository.AddAsync(@"C:\b", HiddenScope.Subtree);
        clock.Advance(TimeSpan.FromDays(1));
        await repository.AddAsync(@"C:\z", HiddenScope.Subtree);
        await repository.AddAsync(@"C:\a", HiddenScope.Subtree);

        var rules = await repository.ListAsync();

        Assert.Equal([@"C:\a", @"C:\z", @"C:\b"], rules.Select(r => r.Path));
    }

    /// <summary>レコードを 1 件も持たない指定も出す。ここでしか解除できない。</summary>
    [Fact]
    public async Task List_IncludesRulesWithoutAnyRecord()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.HiddenRules.AddAsync(@"D:\まだ使っていない置き場", HiddenScope.Subtree);

        Assert.Single(await db.HiddenRules.ListAsync());
    }

    [Fact]
    public async Task List_FiltersByPathIgnoringCase()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.HiddenRules.AddAsync(@"C:\Temp\Downloads", HiddenScope.Subtree);
        await db.HiddenRules.AddAsync(@"C:\Work\Reports", HiddenScope.Subtree);

        var rules = await db.HiddenRules.ListAsync("downloads");

        Assert.Equal(@"C:\Temp\Downloads", Assert.Single(rules).Path);
    }

    [Fact]
    public async Task FindMatching_ReturnsEveryRuleThatCovers()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.HiddenRules.AddAsync(Temp, HiddenScope.Subtree);
        await db.HiddenRules.AddAsync(TempFile, HiddenScope.Exact);
        await db.HiddenRules.AddAsync(@"C:\other", HiddenScope.Subtree);

        var matching = await db.HiddenRules.FindMatchingAsync(TextNormalizer.NormalizePath(TempFile));

        Assert.Equal(2, matching.Count);
    }

    // ---- 移行----

    /// <summary>版 1 の DB を開くと版 2 へ上がり、既存行は表示のまま残る。</summary>
    [Fact]
    public async Task Migration_FromVersion1_KeepsExistingRowsVisible()
    {
        await using var database = TestDatabase.CreateEmpty();

        using (var connection = database.Factory.CreateAndOpen())
        {
            using var create = connection.CreateCommand();
            create.CommandText = Schema.SchemaDefinition.CreateVersion1;
            create.ExecuteNonQuery();

            using var insert = connection.CreateCommand();
            insert.CommandText =
                """
                INSERT INTO recent_entries (
                    shortcut_created_date, target_path_key, target_path,
                    display_name, display_name_key, target_kind,
                    shortcut_path, shortcut_created_at, shortcut_modified_at,
                    last_used_at, last_used_date, last_synced_at)
                VALUES (20260809, 'c:\a.txt', 'C:\a.txt', 'a.txt', 'a.txt', 0,
                        'C:\Recent\a.lnk', '2026-08-09', '2026-08-09',
                        '2026-08-09', 20260809, '2026-08-09');
                """;
            insert.ExecuteNonQuery();

            SqliteConnectionFactory.Execute(connection, "PRAGMA user_version=1;");
        }

        using (var connection = database.Factory.CreateAndOpen())
        {
            var result = Schema.SchemaMigrator.Migrate(connection);

            Assert.Equal(Schema.SchemaMigrationOutcome.Migrated, result.Outcome);
            Assert.Equal(1, result.FromVersion);

            // 版 1 の DB は現在版まで一気に上がる。版 3（アプリ一覧）を足した後は 3 になる。
            Assert.Equal(Schema.SchemaDefinition.CurrentVersion, result.ToVersion);

            using var command = connection.CreateCommand();
            command.CommandText = "SELECT target_visible FROM recent_entries;";
            Assert.Equal(1, Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));

            using var rules = connection.CreateCommand();
            rules.CommandText = "SELECT COUNT(*) FROM hidden_rules;";
            Assert.Equal(0L, Convert.ToInt64(rules.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    /// <summary>テスト内で時刻を進めるための時計。指定した日の並びを確かめるために使う。</summary>
    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public void Advance(TimeSpan delta) => _now += delta;
    }
}
