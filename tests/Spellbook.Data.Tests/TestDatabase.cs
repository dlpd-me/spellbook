using Microsoft.Data.Sqlite;
using Spellbook.Core.Domain;
using Spellbook.Core.Time;
using Spellbook.Data.Schema;

namespace Spellbook.Data.Tests;

/// <summary>
/// 一時ファイルの DB を用意するテスト用の土台。
/// </summary>
internal sealed class TestDatabase : IAsyncDisposable
{
    private readonly string _directory;

    private TestDatabase(string directory)
    {
        _directory = directory;
        DatabasePath = Path.Combine(directory, "recent.db");
        Factory = new SqliteConnectionFactory(DatabasePath);
        WriteQueue = new WriteQueue(Factory);
        Repository = new SqliteRecentEntryRepository(Factory, WriteQueue);
        HiddenRules = new SqliteHiddenRuleRepository(Factory, WriteQueue);
        AppEntries = new SqliteAppEntryRepository(Factory, WriteQueue);
        Favorites = new SqliteFavoriteRepository(Factory, WriteQueue);
    }

    public string DatabasePath { get; }

    public SqliteConnectionFactory Factory { get; }

    public WriteQueue WriteQueue { get; }

    public SqliteRecentEntryRepository Repository { get; }

    public SqliteHiddenRuleRepository HiddenRules { get; }

    public SqliteAppEntryRepository AppEntries { get; }

    public SqliteFavoriteRepository Favorites { get; }

    /// <summary>スキーマを作成済みの DB を用意する。</summary>
    public static TestDatabase CreateWithSchema()
    {
        var database = CreateEmpty();
        using var connection = database.Factory.CreateAndOpen();
        SchemaMigrator.Migrate(connection);
        return database;
    }

    /// <summary>ファイルを作らずパスだけ用意する。</summary>
    public static TestDatabase CreateEmpty()
    {
        var directory = Path.Combine(Path.GetTempPath(), "spellbook-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return new TestDatabase(directory);
    }

    public SqliteConnection OpenConnection() => Factory.CreateAndOpen();

    /// <summary>基準となる日時。テストの期待値を固定するため。</summary>
    public static DateTimeOffset BaseTime { get; } =
        new(2026, 8, 9, 13, 12, 33, 120, TimeSpan.FromHours(9));

    /// <summary>テスト用の <see cref="RecentEntry"/> を作る。派生列は計算済み。</summary>
    public static RecentEntry Entry(
        string targetPath = @"C:\Users\taro\Documents\議事録.docx",
        DateTimeOffset? lastUsedAt = null,
        DateTimeOffset? shortcutCreatedAt = null,
        TargetKind kind = TargetKind.File,
        string? displayName = null,
        LinkState linkState = LinkState.Unknown)
    {
        var used = lastUsedAt ?? BaseTime;
        var created = shortcutCreatedAt ?? BaseTime;
        var name = displayName ?? Core.Text.TextNormalizer.GetDisplayName(targetPath);

        return RecentEntryFactory.WithDerived(new RecentEntry
        {
            ShortcutCreatedDate = 0,
            TargetPathKey = string.Empty,
            TargetPath = targetPath,
            DisplayName = name,
            DisplayNameKey = string.Empty,
            TargetKind = kind,
            Extension = kind == TargetKind.Folder ? string.Empty : Core.Text.TextNormalizer.GetExtension(targetPath),
            ShortcutPath = @"C:\Recent\" + name + ".lnk",
            ShortcutCreatedAt = created,
            ShortcutModifiedAt = used,
            IconSourcePath = targetPath,
            LastUsedAt = used,
            LastUsedDate = Timestamps.ToDateKey(used),
            LastSyncedAt = BaseTime,
            LinkState = linkState,
        });
    }

    public async ValueTask DisposeAsync()
    {
        await WriteQueue.DisposeAsync();

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // 後始末に失敗してもテストの成否には関係しない。
        }
    }
}
