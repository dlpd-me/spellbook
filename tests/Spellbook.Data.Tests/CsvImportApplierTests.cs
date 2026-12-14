using System.Text;
using Spellbook.Core.Csv;
using Spellbook.Core.Domain;
using Spellbook.Core.Search;
using Xunit;

namespace Spellbook.Data.Tests;

/// <summary>CSV インポートの反映手順のテスト。</summary>
public sealed class CsvImportApplierTests
{
    private static readonly DateTimeOffset ImportedAt = TestDatabase.BaseTime.AddDays(1);

    private static string Csv(params string[] lines) =>
        string.Join("\r\n", lines) + "\r\n";

    private static string ExportOf(params RecentEntry[] entries)
    {
        var builder = new StringBuilder(RecentEntryCsvExporter.WriteHeader());
        foreach (var entry in entries)
        {
            builder.Append(RecentEntryCsvExporter.WriteRow(entry));
        }

        return builder.ToString();
    }

    private static async Task<CsvImportOutcome> ImportAsync(TestDatabase db, string csv)
    {
        var parsed = RecentEntryCsvImporter.Parse(csv, ImportedAt);
        Assert.True(parsed.IsValid, string.Join(" / ", parsed.Errors.Select(e => e.Detail)));

        return await new CsvImportApplier(db.WriteQueue).ApplyAsync(parsed);
    }

    private static Task<RecentEntry?> FindAsync(TestDatabase db, RecentEntry reference) =>
        db.Repository.FindAsync(reference.ShortcutCreatedDate, reference.TargetPathKey);

    [Fact]
    public async Task NewRows_AreAdded()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var entry = TestDatabase.Entry();

        var outcome = await ImportAsync(db, ExportOf(entry));

        Assert.Equal(new CsvImportOutcome(Added: 1, Updated: 0), outcome);
        Assert.Equal(entry, await FindAsync(db, entry));
    }

    [Fact]
    public async Task ExistingRows_AreUpdated()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var entry = TestDatabase.Entry();
        await db.Repository.UpsertAsync([entry]);

        var outcome = await ImportAsync(db, ExportOf(entry with { DisplayName = "上書き後" }));

        Assert.Equal(new CsvImportOutcome(Added: 0, Updated: 1), outcome);
        Assert.Equal("上書き後", (await FindAsync(db, entry))!.DisplayName);
    }

    [Fact]
    public async Task OmittedColumn_KeepsExistingValue()
    {
        // ヘッダに列が無い＝省略。既存値を保持する。
        await using var db = TestDatabase.CreateWithSchema();
        var entry = TestDatabase.Entry() with { LinkDescription = "既存の説明", IconIndex = 7 };
        await db.Repository.UpsertAsync([entry]);

        await ImportAsync(db, Csv(
            "shortcut_path,target_path,target_kind,shortcut_created_at,shortcut_modified_at",
            $"C:\\r\\x.lnk,{entry.TargetPath},File,"
            + $"{Core.Time.Timestamps.Format(entry.ShortcutCreatedAt)},"
            + $"{Core.Time.Timestamps.Format(entry.ShortcutModifiedAt)}"));

        var stored = await FindAsync(db, entry);

        Assert.Equal("既存の説明", stored!.LinkDescription);
        Assert.Equal(7, stored.IconIndex);
    }

    [Fact]
    public async Task PresentButEmptyColumn_OverwritesWithDefault()
    {
        // ヘッダにあって値が空＝既定値で上書き。
        await using var db = TestDatabase.CreateWithSchema();
        var entry = TestDatabase.Entry() with { LinkDescription = "既存の説明" };
        await db.Repository.UpsertAsync([entry]);

        await ImportAsync(db, Csv(
            "shortcut_path,target_path,target_kind,shortcut_created_at,shortcut_modified_at,link_description",
            $"C:\\r\\x.lnk,{entry.TargetPath},File,"
            + $"{Core.Time.Timestamps.Format(entry.ShortcutCreatedAt)},"
            + $"{Core.Time.Timestamps.Format(entry.ShortcutModifiedAt)},"));

        Assert.Equal(string.Empty, (await FindAsync(db, entry))!.LinkDescription);
    }

    [Fact]
    public async Task LastUsedAt_IsNotGuardedByMax()
    {
        // インポートでは MAX() を使わず CSV の値をそのまま採用する。
        // 同期の upsert と挙動が違う点。
        await using var db = TestDatabase.CreateWithSchema();
        var newer = TestDatabase.BaseTime;
        var older = TestDatabase.BaseTime.AddDays(-3);

        await db.Repository.UpsertAsync([TestDatabase.Entry(lastUsedAt: newer)]);
        await ImportAsync(db, ExportOf(TestDatabase.Entry(lastUsedAt: older)));

        var stored = await FindAsync(db, TestDatabase.Entry());

        Assert.Equal(older, stored!.LastUsedAt);
        Assert.Equal(Core.Time.Timestamps.ToDateKey(older), stored.LastUsedDate);
    }

    [Fact]
    public async Task OmittedLastUsedAt_KeepsExistingValue()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var entry = TestDatabase.Entry(lastUsedAt: TestDatabase.BaseTime);
        await db.Repository.UpsertAsync([entry]);

        await ImportAsync(db, Csv(
            "shortcut_path,target_path,target_kind,shortcut_created_at,shortcut_modified_at",
            $"C:\\r\\x.lnk,{entry.TargetPath},File,"
            + $"{Core.Time.Timestamps.Format(entry.ShortcutCreatedAt)},"
            + $"{Core.Time.Timestamps.Format(TestDatabase.BaseTime.AddDays(-9))}"));

        Assert.Equal(TestDatabase.BaseTime, (await FindAsync(db, entry))!.LastUsedAt);
    }

    [Fact]
    public async Task LinkState_IsAppliedWhenPresent()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var entry = TestDatabase.Entry();
        await db.Repository.UpsertAsync([entry]);

        await ImportAsync(db, ExportOf(entry with { LinkState = LinkState.Missing }));

        Assert.Equal(LinkState.Missing, (await FindAsync(db, entry))!.LinkState);
    }

    [Fact]
    public async Task LinkState_IsNotClearedWhenTheImportedLastUsedAtIsNewer()
    {
        // 同期の upsertは「Missing のまま last_used_at が進んだら Unknown」だが、
        // インポートは別の SQL を使い、CSV の値をそのまま書く。
        // 片方のつもりで両方の SQL を変えると、この期待が壊れる。
        await using var db = TestDatabase.CreateWithSchema();
        var entry = TestDatabase.Entry();
        await db.Repository.UpsertAsync([entry]);

        var newer = entry with
        {
            LastUsedAt = entry.LastUsedAt.AddDays(1),
            LastUsedDate = Core.Time.Timestamps.ToDateKey(entry.LastUsedAt.AddDays(1)),
            LinkState = LinkState.Missing,
        };

        await ImportAsync(db, ExportOf(newer));

        var stored = await FindAsync(db, entry);
        Assert.Equal(newer.LastUsedAt, stored!.LastUsedAt);
        Assert.Equal(LinkState.Missing, stored.LinkState);
    }

    [Fact]
    public async Task DerivedColumns_AreRecomputed()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var entry = TestDatabase.Entry(@"C:\A\MixedCase.TXT");

        await ImportAsync(db, ExportOf(entry));

        var stored = await FindAsync(db, entry);
        Assert.Equal(@"c:\a\mixedcase.txt", stored!.TargetPathKey);
        Assert.Equal(Core.Time.Timestamps.ToDateKey(entry.LastUsedAt), stored.LastUsedDate);
    }

    [Fact]
    public async Task Import_DoesNotDeleteRecordsAbsentFromCsv()
    {
        // インポートは追加と更新のみ。
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync(
        [
            TestDatabase.Entry(@"C:\a\keep.txt"),
            TestDatabase.Entry(@"C:\a\also-keep.txt"),
        ]);

        await ImportAsync(db, ExportOf(TestDatabase.Entry(@"C:\a\new.txt")));

        Assert.Equal(3, await db.Repository.CountAsync());
    }

    [Fact]
    public async Task InvalidResult_IsRejectedWithoutTouchingDatabase()
    {
        await using var db = TestDatabase.CreateWithSchema();
        await db.Repository.UpsertAsync([TestDatabase.Entry()]);

        var parsed = RecentEntryCsvImporter.Parse("target_path\r\nC:\\a\\b.txt\r\n", ImportedAt);
        var applier = new CsvImportApplier(db.WriteQueue);

        Assert.False(parsed.IsValid);
        await Assert.ThrowsAsync<RepositoryException>(() => applier.ApplyAsync(parsed));
        Assert.Equal(1, await db.Repository.CountAsync());
    }

    [Fact]
    public async Task Progress_IsReportedEveryThousandRows()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var entries = Enumerable.Range(0, 2500)
            .Select(i => TestDatabase.Entry($@"C:\a\{i:D5}.txt"))
            .ToArray();

        var reported = new List<int>();
        var parsed = RecentEntryCsvImporter.Parse(ExportOf(entries), ImportedAt);
        await new CsvImportApplier(db.WriteQueue)
            .ApplyAsync(parsed, new Progress<int>(reported.Add));

        // Progress<T> はコールバックが非同期なので、件数ではなく最終値で確認する。
        await Task.Delay(200);
        Assert.Contains(2500, reported);
    }

    [Fact]
    public async Task RoundTrip_ExportThenImportKeepsRecords()
    {
        await using var db = TestDatabase.CreateWithSchema();
        var entries = new[]
        {
            TestDatabase.Entry(@"C:\a\1.txt"),
            TestDatabase.Entry(@"\\server\share\2.txt"),
            TestDatabase.Entry(@"C:\a\folder", kind: TargetKind.Folder),
        };
        await db.Repository.UpsertAsync(entries);

        var exported = new StringBuilder(RecentEntryCsvExporter.WriteHeader());
        await foreach (var entry in db.Repository.EnumerateAllAsync())
        {
            exported.Append(RecentEntryCsvExporter.WriteRow(entry));
        }

        await using var restored = TestDatabase.CreateWithSchema();
        var outcome = await ImportAsync(restored, exported.ToString());

        Assert.Equal(3, outcome.Added);

        var original = await db.Repository.SearchAsync(SearchQuery.Empty, null, 50);
        var reloaded = await restored.Repository.SearchAsync(SearchQuery.Empty, null, 50);
        Assert.Equal(original.Select(r => r.TargetPath), reloaded.Select(r => r.TargetPath));
    }
}
