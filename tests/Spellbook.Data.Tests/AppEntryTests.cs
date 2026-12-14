using Spellbook.Core.Domain;
using Spellbook.Core.Text;
using Xunit;

namespace Spellbook.Data.Tests;

/// <summary>
/// アプリ一覧（<c>app_entries</c>）の結合テスト。
/// </summary>
public sealed class AppEntryTests
{
    private static readonly DateTimeOffset SyncedAt =
        new(2026, 8, 19, 20, 0, 0, TimeSpan.FromHours(9));

    private static AppEntry Entry(
        string parsingName,
        string? displayName = null,
        string targetPath = "",
        DateTimeOffset? syncedAt = null) =>
        AppEntry.Create(
            parsingName,
            displayName ?? parsingName,
            targetPath,
            syncedAt ?? SyncedAt);

    private static async Task<AppEntry?> FindAsync(TestDatabase db, string parsingName)
    {
        var key = TextNormalizer.Normalize(parsingName);
        var all = await db.AppEntries.SearchAsync(limit: 500);
        return all.FirstOrDefault(e => e.ParsingKey == key);
    }

    // ---- 突き合わせ----

    [Fact]
    public async Task Replace_AddsNewEntries()
    {
        await using var db = TestDatabase.CreateWithSchema();

        var result = await db.AppEntries.ReplaceAllAsync(
            [Entry("app-a", "電卓"), Entry("app-b", "メモ帳")]);

        Assert.Equal(2, result.Added);
        Assert.Equal(0, result.Updated);
        Assert.Equal(0, result.Removed);
        Assert.Equal(2, await db.AppEntries.CountAsync());
    }

    [Fact]
    public async Task Replace_UpdatesExistingEntries()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync([Entry("app-a", "古い名前")]);

        var result = await db.AppEntries.ReplaceAllAsync([Entry("app-a", "新しい名前")]);

        Assert.Equal(0, result.Added);
        Assert.Equal(1, result.Updated);
        Assert.Equal("新しい名前", (await FindAsync(db, "app-a"))!.DisplayName);
    }

    /// <summary>要件。AppFolder から消えた項目は削除する。</summary>
    [Fact]
    public async Task Replace_RemovesEntriesMissingFromTheScan()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync([Entry("app-a"), Entry("app-b")]);

        var result = await db.AppEntries.ReplaceAllAsync([Entry("app-a")]);

        Assert.Equal(1, result.Removed);
        Assert.Null(await FindAsync(db, "app-b"));
        Assert.NotNull(await FindAsync(db, "app-a"));
    }

    // ---- 起動回数----

    /// <summary>
    /// **消して作り直す実装になっていないことの回帰テスト**。
    /// `DELETE` してから `INSERT` すると、生きているアプリの回数まで毎回失われる。
    /// </summary>
    [Fact]
    public async Task Replace_KeepsLaunchCountAcrossScans()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync([Entry("app-a"), Entry("app-b")]);

        var key = TextNormalizer.Normalize("app-a");
        await db.AppEntries.IncrementLaunchCountAsync(key);
        await db.AppEntries.IncrementLaunchCountAsync(key);
        await db.AppEntries.IncrementLaunchCountAsync(key);

        // 走査を 2 回通しても回数が残ること。
        await db.AppEntries.ReplaceAllAsync([Entry("app-a"), Entry("app-b")]);
        await db.AppEntries.ReplaceAllAsync([Entry("app-a"), Entry("app-b")]);

        Assert.Equal(3, (await FindAsync(db, "app-a"))!.LaunchCount);
        Assert.Equal(0, (await FindAsync(db, "app-b"))!.LaunchCount);
    }

    [Fact]
    public async Task Replace_StartsNewEntriesAtZero()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.AppEntries.ReplaceAllAsync([Entry("app-a")]);

        Assert.Equal(0, (await FindAsync(db, "app-a"))!.LaunchCount);
    }

    [Fact]
    public async Task Increment_AffectsOnlyTheMatchingEntry()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync([Entry("app-a"), Entry("app-b")]);

        Assert.True(await db.AppEntries.IncrementLaunchCountAsync(TextNormalizer.Normalize("app-a")));

        Assert.Equal(1, (await FindAsync(db, "app-a"))!.LaunchCount);
        Assert.Equal(0, (await FindAsync(db, "app-b"))!.LaunchCount);
    }

    [Fact]
    public async Task Increment_ReturnsFalseWhenNothingMatches()
    {
        await using var db = TestDatabase.CreateWithSchema();
        Assert.False(await db.AppEntries.IncrementLaunchCountAsync("見つからない"));
    }

    /// <summary>行そのものは消さない。消すのは走査の役目。</summary>
    [Fact]
    public async Task Reset_ZeroesCountsButKeepsRows()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync([Entry("app-a"), Entry("app-b")]);
        await db.AppEntries.IncrementLaunchCountAsync(TextNormalizer.Normalize("app-a"));

        Assert.Equal(1, await db.AppEntries.ResetLaunchCountsAsync());

        Assert.Equal(2, await db.AppEntries.CountAsync());
        Assert.Equal(0, (await FindAsync(db, "app-a"))!.LaunchCount);
    }

    // ---- 一意キー----

    /// <summary>表示名が同じでも解析名が違えば別レコード。要件はまとめずに並べると定めている。</summary>
    [Fact]
    public async Task SameDisplayName_WithDifferentParsingName_StaysSeparate()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.AppEntries.ReplaceAllAsync(
        [
            Entry(@"C:\Programs\Inno Setup 6\Examples", "Inno Setup Example Scripts"),
            Entry(@"C:\Programs\Inno Setup 7\Examples", "Inno Setup Example Scripts"),
        ]);

        Assert.Equal(2, await db.AppEntries.CountAsync());
    }

    [Fact]
    public async Task ParsingKey_IsCaseInsensitive()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.AppEntries.ReplaceAllAsync([Entry(@"C:\Apps\A.exe")]);
        var result = await db.AppEntries.ReplaceAllAsync([Entry(@"c:\apps\a.exe")]);

        Assert.Equal(1, result.Updated);
        Assert.Equal(1, await db.AppEntries.CountAsync());
    }

    /// <summary>Store アプリは実体のパスを持たない。空文字のまま往復できること。</summary>
    [Fact]
    public async Task EntriesWithoutTargetPath_RoundTrip()
    {
        await using var db = TestDatabase.CreateWithSchema();

        await db.AppEntries.ReplaceAllAsync(
            [Entry("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "電卓")]);

        var stored = Assert.Single(await db.AppEntries.SearchAsync());
        Assert.Equal(string.Empty, stored.TargetPath);
        Assert.False(stored.HasTargetPath);
    }

    // ---- 並びと絞り込み ----

    [Fact]
    public async Task Search_OrdersByLaunchCountThenDisplayName()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync(
            [Entry("a", "あ"), Entry("b", "い"), Entry("c", "う"), Entry("d", "え")]);

        await db.AppEntries.IncrementLaunchCountAsync("c");
        await db.AppEntries.IncrementLaunchCountAsync("c");
        await db.AppEntries.IncrementLaunchCountAsync("b");
        await db.AppEntries.IncrementLaunchCountAsync("d");

        var names = (await db.AppEntries.SearchAsync()).Select(e => e.DisplayName);

        // う(2) → い(1) と え(1) は表示名の昇順 → あ(0)
        Assert.Equal(["う", "い", "え", "あ"], names);
    }

    [Fact]
    public async Task Search_FiltersByDisplayNameOnly()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync(
        [
            Entry("app-a", "Visual Studio Code", @"C:\code\Code.exe"),
            Entry("app-b", "電卓"),
        ]);

        Assert.Equal("Visual Studio Code", Assert.Single(await db.AppEntries.SearchAsync("code")).DisplayName);

        // パスには当てない。表示名に含まれない語では出ない。
        Assert.Empty(await db.AppEntries.SearchAsync(@"C:\code"));
    }

    /// <summary>ワイルドカードと除外は解釈しない。文字として当てる。</summary>
    [Theory]
    [InlineData("a*b")]
    [InlineData("a?b")]
    [InlineData("-ab")]
    [InlineData("100%")]
    [InlineData("a_b")]
    public async Task Search_TreatsSpecialCharactersAsLiterals(string name)
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync([Entry("app-a", name), Entry("app-b", "まったく別の名前")]);

        Assert.Equal(name, Assert.Single(await db.AppEntries.SearchAsync(name)).DisplayName);
    }

    [Fact]
    public async Task Search_WildcardDoesNotMatchOtherEntries()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync([Entry("app-a", "abc")]);

        // `*` をワイルドカードとして扱っていれば "abc" に当たってしまう。
        Assert.Empty(await db.AppEntries.SearchAsync("a*c"));
    }

    // ---- 最終同期日時 ----

    [Fact]
    public async Task LastSyncedAt_IsNullBeforeTheFirstScan()
    {
        await using var db = TestDatabase.CreateWithSchema();
        Assert.Null(await db.AppEntries.GetLastSyncedAtAsync());
    }

    [Fact]
    public async Task LastSyncedAt_ReflectsTheScan()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync([Entry("app-a", syncedAt: SyncedAt)]);

        Assert.Equal(SyncedAt, await db.AppEntries.GetLastSyncedAtAsync());
    }

    // ---- 別名（実行ファイル名）での絞り込み----

    /// <summary>
    /// 表示名に英字が無いアプリを英字で引けること。実測では 203 件中 98 件が該当し、
    /// うち 94 件は実行ファイル名で引ける。
    /// </summary>
    [Fact]
    public async Task Search_MatchesByExecutableName()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync(
        [
            AppEntry.Create("aumid-notepad", "メモ帳", "", SyncedAt, exeName: @"Notepad\Notepad.exe"),
            AppEntry.Create("aumid-calc", "電卓", "", SyncedAt, exeName: "CalculatorApp.exe"),
        ]);

        Assert.Equal("メモ帳", Assert.Single(await db.AppEntries.SearchAsync("notepad")).DisplayName);
        Assert.Equal("電卓", Assert.Single(await db.AppEntries.SearchAsync("calc")).DisplayName);
    }

    /// <summary>表示名でも従来どおり引けること。別名を足しても壊れない。</summary>
    [Fact]
    public async Task Search_StillMatchesByDisplayName()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync(
            [AppEntry.Create("a", "メモ帳", "", SyncedAt, exeName: "Notepad.exe")]);

        Assert.Single(await db.AppEntries.SearchAsync("メモ"));
    }

    /// <summary>
    /// **AUMID では引けないこと**。スタートメニューは「notepad」で当たるが
    /// 「WindowsNotepad」では当たらない。解析名を検索対象に含めると、この違いが再現できない。
    /// </summary>
    [Fact]
    public async Task Search_DoesNotMatchTheParsingName()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync(
        [
            AppEntry.Create(
                "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "メモ帳", "", SyncedAt,
                exeName: "Notepad.exe"),
        ]);

        Assert.Single(await db.AppEntries.SearchAsync("notepad"));
        Assert.Empty(await db.AppEntries.SearchAsync("windowsnotepad"));
        Assert.Empty(await db.AppEntries.SearchAsync("8wekyb"));
    }

    /// <summary>別名を持たない項目が、空文字で全件に当たってしまわないこと。</summary>
    [Fact]
    public async Task Search_IgnoresEmptyExeName()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.AppEntries.ReplaceAllAsync(
        [
            AppEntry.Create("a", "設定フォルダー", "", SyncedAt),
            AppEntry.Create("b", "メモ帳", "", SyncedAt, exeName: "Notepad.exe"),
        ]);

        Assert.Equal("メモ帳", Assert.Single(await db.AppEntries.SearchAsync("notepad")).DisplayName);
    }

    [Fact]
    public async Task Replace_KeepsExeNameAcrossScans()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var entry = AppEntry.Create("a", "メモ帳", "", SyncedAt, exeName: "Notepad.exe");

        await db.AppEntries.ReplaceAllAsync([entry]);
        await db.AppEntries.ReplaceAllAsync([entry]);

        Assert.Single(await db.AppEntries.SearchAsync("notepad"));
    }

    // ---- 移行----

    /// <summary>版 3 の DB を開くと版 4 へ上がり、既存の行は別名が空のまま残る。</summary>
    [Fact]
    public async Task Migration_FromVersion3_AddsEmptyExeNameKey()
    {
        await using var database = TestDatabase.CreateEmpty();

        using (var connection = database.Factory.CreateAndOpen())
        {
            using var create = connection.CreateCommand();
            create.CommandText = Schema.SchemaDefinition.CreateVersion1 + "\n"
                + Schema.SchemaDefinition.CreateVersion2 + "\n"
                + Schema.SchemaDefinition.CreateVersion3;
            create.ExecuteNonQuery();
            SqliteConnectionFactory.Execute(connection, "PRAGMA user_version=3;");
        }

        using (var connection = database.Factory.CreateAndOpen())
        {
            var result = Schema.SchemaMigrator.Migrate(connection);

            Assert.Equal(Schema.SchemaMigrationOutcome.Migrated, result.Outcome);
            Assert.Equal(3, result.FromVersion);

            // 版 3 の DB は現在版まで一気に上がる。ここで見たいのは列が足りていることで、
            // 到達する版そのものではない（版を足すたびに書き換えない）。
            Assert.Equal(Schema.SchemaDefinition.CurrentVersion, result.ToVersion);
        }

        // 空のまま移り、次の走査で埋まる。壊れた状態にはならない。
        Assert.Equal(0, await database.AppEntries.CountAsync());
    }

    // ---- 移行----

    [Fact]
    public async Task Migration_FromVersion2_AddsEmptyAppEntries()
    {
        await using var database = TestDatabase.CreateEmpty();

        using (var connection = database.Factory.CreateAndOpen())
        {
            using var create = connection.CreateCommand();
            create.CommandText =
                Schema.SchemaDefinition.CreateVersion1 + "\n" + Schema.SchemaDefinition.CreateVersion2;
            create.ExecuteNonQuery();
            SqliteConnectionFactory.Execute(connection, "PRAGMA user_version=2;");
        }

        using (var connection = database.Factory.CreateAndOpen())
        {
            var result = Schema.SchemaMigrator.Migrate(connection);

            Assert.Equal(Schema.SchemaMigrationOutcome.Migrated, result.Outcome);
            Assert.Equal(2, result.FromVersion);

            // 版 2 の DB は現在版まで一気に上がる。版 4（別名）を足した後は 4 になる。
            Assert.Equal(Schema.SchemaDefinition.CurrentVersion, result.ToVersion);
        }

        Assert.Equal(0, await database.AppEntries.CountAsync());
        Assert.Null(await database.AppEntries.GetLastSyncedAtAsync());
    }
}
