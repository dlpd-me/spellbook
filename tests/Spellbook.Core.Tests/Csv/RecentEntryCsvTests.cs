using System.Text;
using Spellbook.Core.Csv;
using Spellbook.Core.Domain;
using Spellbook.Core.Time;
using Xunit;

namespace Spellbook.Core.Tests.Csv;

/// <summary>CSV 仕様に対する単体テスト。</summary>
public sealed class RecentEntryCsvTests
{
    private static readonly DateTimeOffset Sample =
        new(2026, 8, 9, 13, 12, 33, 120, TimeSpan.FromHours(9));

    private static RecentEntry CreateEntry(
        string targetPath = @"C:\Users\taro\Documents\議事録.docx",
        TargetKind kind = TargetKind.File) =>
        RecentEntryFactory.WithDerived(new RecentEntry
        {
            ShortcutCreatedDate = 0,
            TargetPathKey = string.Empty,
            TargetPath = targetPath,
            DisplayName = Core.Text.TextNormalizer.GetDisplayName(targetPath),
            DisplayNameKey = string.Empty,
            TargetKind = kind,
            Extension = kind == TargetKind.Folder ? string.Empty : Core.Text.TextNormalizer.GetExtension(targetPath),
            ShortcutPath = @"C:\Users\taro\AppData\Roaming\Microsoft\Windows\Recent\議事録.lnk",
            ShortcutCreatedAt = Sample,
            ShortcutModifiedAt = Sample.AddHours(1),
            LinkDescription = "説明",
            LinkWorkingDirectory = @"C:\work",
            LinkArguments = "--flag",
            LinkHotkey = 0x0641,
            LinkCreatedAt = Sample.AddDays(-1),
            LinkModifiedAt = null,
            LinkAccessedAt = null,
            IconSourcePath = targetPath,
            IconIndex = 2,
            LastUsedAt = Sample.AddHours(1),
            LastUsedDate = 0,
            LastSyncedAt = Sample.AddHours(2),
            LinkState = LinkState.Exists,
        });

    private static string BuildCsv(params RecentEntry[] entries)
    {
        var builder = new StringBuilder(RecentEntryCsvExporter.WriteHeader());
        foreach (var entry in entries)
        {
            builder.Append(RecentEntryCsvExporter.WriteRow(entry));
        }

        return builder.ToString();
    }

    // ---- エクスポート ----

    [Fact]
    public void Header_Has19ColumnsInDefinedOrder()
    {
        Assert.Equal(19, CsvFormat.Columns.Length);
        Assert.Equal(
            "shortcut_path,target_path,display_name,target_kind,extension,shortcut_created_at,"
            + "shortcut_modified_at,link_description,link_working_directory,link_arguments,link_hotkey,"
            + "link_created_at,link_modified_at,link_accessed_at,icon_source_path,icon_index,"
            + "last_used_at,last_synced_at,link_state\r\n",
            RecentEntryCsvExporter.WriteHeader());
    }

    [Fact]
    public void DerivedColumnsAreNotExported()
    {
        foreach (var derived in new[]
                 {
                     "id", "target_path_key", "display_name_key", "shortcut_created_date", "last_used_date",
                 })
        {
            Assert.DoesNotContain(derived, CsvFormat.Columns);
        }
    }

    [Fact]
    public void Row_UsesCrlfAndStorageDateFormat()
    {
        var row = RecentEntryCsvExporter.WriteRow(CreateEntry());

        Assert.EndsWith("\r\n", row, StringComparison.Ordinal);
        Assert.Contains(Timestamps.Format(Sample), row, StringComparison.Ordinal);
    }

    [Fact]
    public void NullTimestamps_BecomeEmptyFields()
    {
        var fields = RecentEntryCsvExporter.ToFields(CreateEntry());

        Assert.Equal(string.Empty, fields[CsvFormat.Columns.IndexOf(CsvFormat.LinkModifiedAt)]);
        Assert.Equal(string.Empty, fields[CsvFormat.Columns.IndexOf(CsvFormat.LinkAccessedAt)]);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("with,comma", "\"with,comma\"")]
    [InlineData("with\"quote", "\"with\"\"quote\"")]
    [InlineData("with\r\nnewline", "\"with\r\nnewline\"")]
    public void FieldsWithSpecialCharacters_AreQuoted(string value, string expected)
    {
        var builder = new StringBuilder();
        CsvTextWriter.AppendField(builder, value);

        Assert.Equal(expected, builder.ToString());
    }

    [Fact]
    public void ExportEncoding_HasBom() =>
        Assert.Equal([0xEF, 0xBB, 0xBF], RecentEntryCsvExporter.Encoding.GetPreamble());

    [Fact]
    public void Sort_IsLastUsedDescendingThenTargetPath()
    {
        var older = CreateEntry(@"C:\z.txt") with { LastUsedAt = Sample.AddDays(-1) };
        var newerB = CreateEntry(@"C:\b.txt");
        var newerA = CreateEntry(@"C:\a.txt");

        var sorted = RecentEntryCsvExporter.Sort([older, newerB, newerA]).ToArray();

        Assert.Equal([@"C:\a.txt", @"C:\b.txt", @"C:\z.txt"], sorted.Select(e => e.TargetPath));
    }

    // ---- インポート ----

    [Fact]
    public void Import_ReadsAllColumns()
    {
        var original = CreateEntry();

        var result = RecentEntryCsvImporter.Parse(BuildCsv(original), Sample);

        Assert.True(result.IsValid, string.Join(" / ", result.Errors.Select(e => e.Detail)));
        var entry = Assert.Single(result.Rows).Entry;
        Assert.Equal(original.TargetPath, entry.TargetPath);
        Assert.Equal(original.LinkHotkey, entry.LinkHotkey);
        Assert.Equal(LinkState.Exists, entry.LinkState);
    }

    [Fact]
    public void Import_AcceptsBomAndLfAndUnknownColumnsAndReorderedColumns()
    {
        var csv = "\uFEFFtarget_kind,unknown_column,target_path,shortcut_created_at,shortcut_modified_at,shortcut_path\n"
            + "File,ignored,C:\\a\\b.txt,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00,C:\\r\\b.lnk\n";

        var result = RecentEntryCsvImporter.Parse(csv, Sample);

        Assert.True(result.IsValid, string.Join(" / ", result.Errors.Select(e => e.Detail)));
        var entry = Assert.Single(result.Rows).Entry;
        Assert.Equal(@"C:\a\b.txt", entry.TargetPath);
        Assert.DoesNotContain("unknown_column", result.PresentColumns);
    }

    [Fact]
    public void Import_DerivesOmittedOptionalColumns()
    {
        var csv = "shortcut_path,target_path,target_kind,shortcut_created_at,shortcut_modified_at\r\n"
            + "C:\\r\\b.lnk,C:\\a\\Report.TXT,File,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00\r\n";

        var result = RecentEntryCsvImporter.Parse(csv, Sample);

        Assert.True(result.IsValid);
        var entry = Assert.Single(result.Rows).Entry;

        Assert.Equal("Report.TXT", entry.DisplayName);
        Assert.Equal("txt", entry.Extension);
        Assert.Equal(@"C:\a\Report.TXT", entry.IconSourcePath);
        Assert.Equal(0, entry.IconIndex);
        Assert.Equal(LinkState.Unknown, entry.LinkState);
        Assert.Equal(Sample, entry.LastSyncedAt);
        // last_used_at 省略時は shortcut_modified_at。
        Assert.Equal(entry.ShortcutModifiedAt, entry.LastUsedAt);
        // 派生列は必ず再計算する。
        Assert.Equal(@"c:\a\report.txt", entry.TargetPathKey);
        Assert.Equal(20260809, entry.ShortcutCreatedDate);
        Assert.Equal(20260809, entry.LastUsedDate);
    }

    [Fact]
    public void Import_DistinguishesAbsentColumnFromEmptyValue()
    {
        // ヘッダに列が無い＝省略。ヘッダにあって空＝既定値で上書き。
        var withColumn = RecentEntryCsvImporter.Parse(
            "shortcut_path,target_path,target_kind,shortcut_created_at,shortcut_modified_at,link_description\r\n"
            + "C:\\r\\b.lnk,C:\\a\\b.txt,File,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00,\r\n",
            Sample);

        var withoutColumn = RecentEntryCsvImporter.Parse(
            "shortcut_path,target_path,target_kind,shortcut_created_at,shortcut_modified_at\r\n"
            + "C:\\r\\b.lnk,C:\\a\\b.txt,File,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00\r\n",
            Sample);

        Assert.Contains(CsvFormat.LinkDescription, withColumn.PresentColumns);
        Assert.DoesNotContain(CsvFormat.LinkDescription, withoutColumn.PresentColumns);
    }

    [Fact]
    public void Import_FolderHasEmptyExtension()
    {
        var csv = "shortcut_path,target_path,target_kind,shortcut_created_at,shortcut_modified_at,extension\r\n"
            + "C:\\r\\b.lnk,C:\\a\\v1.0,Folder,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00,0\r\n";

        var result = RecentEntryCsvImporter.Parse(csv, Sample);

        Assert.True(result.IsValid);
        Assert.Equal(string.Empty, Assert.Single(result.Rows).Entry.Extension);
    }

    [Fact]
    public void Import_SkipsBlankLines()
    {
        var csv = "shortcut_path,target_path,target_kind,shortcut_created_at,shortcut_modified_at\r\n"
            + "\r\n"
            + "C:\\r\\b.lnk,C:\\a\\b.txt,File,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00\r\n"
            + "\r\n";

        var result = RecentEntryCsvImporter.Parse(csv, Sample);

        Assert.True(result.IsValid);
        Assert.Single(result.Rows);
    }

    [Fact]
    public void Import_QuotedFieldMayContainNewline()
    {
        var csv = "shortcut_path,target_path,target_kind,shortcut_created_at,shortcut_modified_at,link_description\r\n"
            + "C:\\r\\b.lnk,C:\\a\\b.txt,File,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00,\"1 行目\r\n2 行目\"\r\n";

        var result = RecentEntryCsvImporter.Parse(csv, Sample);

        Assert.True(result.IsValid, string.Join(" / ", result.Errors.Select(e => e.Detail)));
        Assert.Equal("1 行目\r\n2 行目", Assert.Single(result.Rows).Entry.LinkDescription);
    }

    // ---- 検証エラー 8 種 ----

    private const string ValidHeader =
        "shortcut_path,target_path,target_kind,shortcut_created_at,shortcut_modified_at";

    private const string ValidRow =
        "C:\\r\\b.lnk,C:\\a\\b.txt,File,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00";

    private static CsvValidationErrorKind FirstError(string csv)
    {
        var result = RecentEntryCsvImporter.Parse(csv, Sample);
        Assert.False(result.IsValid);
        return result.Errors[0].Kind;
    }

    /// <summary>ローカルの壁時計時刻を格納形式の文字列にする。</summary>
    /// <remarks>
    /// 突合キーはローカル日時の日付で、インポートは値をローカル時刻へ直してから
    /// 日付を取る（<see cref="Timestamps.TryParseFlexible"/>）。
    /// オフセットを固定で書くと実行機のタイムゾーン次第で日付が変わる。
    /// 実際、`+09:00` 固定の 01:00 と 23:00 は JST では同じ日、UTC では別の日になり、
    /// CI（UTC）だけ重複と判定されなかった。
    /// </remarks>
    private static string LocalTime(int year, int month, int day, int hour)
    {
        var wallClock = new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Unspecified);
        var offset = TimeZoneInfo.Local.GetUtcOffset(wallClock);

        return Timestamps.Format(new DateTimeOffset(wallClock, offset));
    }

    [Fact]
    public void MissingRequiredColumn() =>
        Assert.Equal(
            CsvValidationErrorKind.MissingRequiredColumn,
            FirstError("target_path,target_kind\r\nC:\\a\\b.txt,File\r\n"));

    [Fact]
    public void MissingRequiredColumn_EmptyFile() =>
        Assert.Equal(CsvValidationErrorKind.MissingRequiredColumn, FirstError(string.Empty));

    [Theory]
    [InlineData(",C:\\a\\b.txt,File,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00")]
    [InlineData("C:\\r\\b.lnk,,File,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00")]
    [InlineData("C:\\r\\b.lnk,C:\\a\\b.txt,,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00")]
    public void MissingRequiredValue(string row) =>
        Assert.Equal(CsvValidationErrorKind.MissingRequiredValue, FirstError($"{ValidHeader}\r\n{row}\r\n"));

    [Fact]
    public void InvalidDateFormat() =>
        Assert.Equal(
            CsvValidationErrorKind.InvalidDateFormat,
            FirstError($"{ValidHeader}\r\nC:\\r\\b.lnk,C:\\a\\b.txt,File,2026/08/09,2026-08-09T14:12:33.120+09:00\r\n"));

    [Fact]
    public void InvalidEnumValue_TargetKind() =>
        Assert.Equal(
            CsvValidationErrorKind.InvalidEnumValue,
            FirstError($"{ValidHeader}\r\nC:\\r\\b.lnk,C:\\a\\b.txt,Directory,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00\r\n"));

    [Fact]
    public void InvalidEnumValue_LinkState() =>
        Assert.Equal(
            CsvValidationErrorKind.InvalidEnumValue,
            FirstError($"{ValidHeader},link_state\r\n{ValidRow},Broken\r\n"));

    [Theory]
    [InlineData("icon_index")]
    [InlineData("link_hotkey")]
    public void InvalidInteger(string column) =>
        Assert.Equal(
            CsvValidationErrorKind.InvalidInteger,
            FirstError($"{ValidHeader},{column}\r\n{ValidRow},abc\r\n"));

    [Fact]
    public void MalformedCsv_UnclosedQuote() =>
        Assert.Equal(
            CsvValidationErrorKind.MalformedCsv,
            FirstError($"{ValidHeader}\r\nC:\\r\\b.lnk,\"unterminated,File,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00\r\n"));

    [Fact]
    public void MalformedCsv_ColumnCountMismatch() =>
        Assert.Equal(
            CsvValidationErrorKind.MalformedCsv,
            FirstError($"{ValidHeader}\r\nC:\\r\\b.lnk,C:\\a\\b.txt,File\r\n"));

    [Fact]
    public void DuplicateIdentity()
    {
        // 突合キーは (shortcut_created_at の日付, 正規化した target_path)。
        // 時刻と大文字小文字が違っても同じキーになる。
        var csv = $"{ValidHeader}\r\n"
            + $"C:\\r\\b.lnk,C:\\a\\b.txt,File,{LocalTime(2026, 8, 9, 1)},{LocalTime(2026, 8, 9, 14)}\r\n"
            + $"C:\\r\\other.lnk,C:\\A\\B.TXT,File,{LocalTime(2026, 8, 9, 23)},{LocalTime(2026, 8, 9, 14)}\r\n";

        Assert.Equal(CsvValidationErrorKind.DuplicateIdentity, FirstError(csv));
    }

    [Fact]
    public void DifferentDate_IsNotDuplicate()
    {
        var csv = $"{ValidHeader}\r\n"
            + $"C:\\r\\b.lnk,C:\\a\\b.txt,File,{LocalTime(2026, 8, 9, 1)},{LocalTime(2026, 8, 9, 14)}\r\n"
            + $"C:\\r\\b.lnk,C:\\a\\b.txt,File,{LocalTime(2026, 8, 10, 1)},{LocalTime(2026, 8, 10, 14)}\r\n";

        var result = RecentEntryCsvImporter.Parse(csv, Sample);

        Assert.True(result.IsValid);
        Assert.Equal(2, result.Rows.Count);
    }

    [Fact]
    public void TooManyRows()
    {
        var builder = new StringBuilder(ValidHeader).Append("\r\n");
        for (var i = 0; i <= CsvFormat.MaxRows; i++)
        {
            builder.Append($"C:\\r\\b.lnk,C:\\a\\{i}.txt,File,2026-08-09T13:12:33.120+09:00,2026-08-09T14:12:33.120+09:00\r\n");
        }

        Assert.Equal(CsvValidationErrorKind.TooManyRows, FirstError(builder.ToString()));
    }

    [Fact]
    public void Errors_AreCappedAt100()
    {
        var builder = new StringBuilder(ValidHeader).Append("\r\n");
        for (var i = 0; i < 150; i++)
        {
            builder.Append($"C:\\r\\b.lnk,C:\\a\\{i}.txt,File,bad-date,2026-08-09T14:12:33.120+09:00\r\n");
        }

        var result = RecentEntryCsvImporter.Parse(builder.ToString(), Sample);

        Assert.Equal(CsvFormat.MaxErrors, result.Errors.Count);
        Assert.True(result.ErrorsTruncated);
    }

    // ---- 往復 ----

    [Fact]
    public void RoundTrip_PreservesAllColumns()
    {
        var original = CreateEntry();

        var result = RecentEntryCsvImporter.Parse(BuildCsv(original), Sample);

        Assert.True(result.IsValid, string.Join(" / ", result.Errors.Select(e => e.Detail)));
        Assert.Equal(original, Assert.Single(result.Rows).Entry);
    }

    [Fact]
    public void RoundTrip_PreservesValuesNeedingQuotes()
    {
        var original = CreateEntry(@"C:\a\name,with""quote.txt") with
        {
            LinkDescription = "1 行目\r\n2 行目",
            LinkArguments = "--path \"C:\\x y\"",
        };

        var result = RecentEntryCsvImporter.Parse(BuildCsv(original), Sample);

        Assert.True(result.IsValid, string.Join(" / ", result.Errors.Select(e => e.Detail)));
        Assert.Equal(original, Assert.Single(result.Rows).Entry);
    }

    [Fact]
    public void RoundTrip_MultipleRows()
    {
        var a = CreateEntry(@"C:\a\1.txt");
        var b = CreateEntry(@"\\server\share\2.txt");
        var c = CreateEntry(@"C:\a\folder", TargetKind.Folder);

        var result = RecentEntryCsvImporter.Parse(BuildCsv(a, b, c), Sample);

        Assert.True(result.IsValid, string.Join(" / ", result.Errors.Select(e => e.Detail)));
        Assert.Equal([a, b, c], result.Rows.Select(r => r.Entry));
    }

    [Fact]
    public void RoundTrip_BomlessAndLfIsAccepted()
    {
        var original = CreateEntry();
        var csv = BuildCsv(original).Replace("\r\n", "\n", StringComparison.Ordinal);

        var result = RecentEntryCsvImporter.Parse(csv, Sample);

        Assert.True(result.IsValid);
        Assert.Equal(original, Assert.Single(result.Rows).Entry);
    }

    [Fact]
    public void DefaultFileName_FollowsPattern() =>
        Assert.Equal("spellbook-export-20260809-131233.csv", CsvFormat.BuildDefaultFileName(Sample));
}
