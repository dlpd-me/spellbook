using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Spellbook.Core.Csv;
using Spellbook.Core.Domain;

namespace Spellbook.Data;

/// <param name="Added">追加した件数。</param>
/// <param name="Updated">更新した件数。</param>
public sealed record CsvImportOutcome(int Added, int Updated);

/// <summary>
/// 検証済みの CSV を DB へ反映する。
/// </summary>
/// <remarks>
/// <para>
/// 同期の全列上書き upsert はそのまま使えない。CSV で省略された任意列に既定値を入れると
/// 既存値を壊すため、**既存行を読んで CSV にある列だけをマージ**してから書き込む。
/// </para>
/// <para>
/// 全体を 1 トランザクションで実行し、失敗したらロールバックする。
/// 「解析に失敗した場合は DB を変更しない」という要件を、書き込み中の失敗にも適用する。
/// </para>
/// <para>
/// 書き込みは <see cref="WriteQueue"/> に載せるため、同期の書き込みと直列化される。
/// </para>
/// </remarks>
public sealed class CsvImportApplier
{
    /// <summary>進捗を通知する行数の単位。</summary>
    public const int ProgressInterval = 1000;

    /// <summary>
    /// インポート用の upsert。同期用のものと 3 か所だけ違う。
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    ///   <item><description><c>last_used_at</c> に <c>MAX()</c> を使わない。利用者が明示的に持ち込んだ値を尊重する</description></item>
    ///   <item><description><c>last_used_date</c> も同じ理由で無条件に上書きする</description></item>
    ///   <item><description><c>link_state</c> を上書きする。CSV で省略されていれば呼び出し前のマージで既存値になっている</description></item>
    /// </list>
    /// <c>shortcut_created_at</c> を更新しないのは 02 と同じ。一意キーの元になる値のため。
    /// </remarks>
    internal const string ImportUpsertSql =
        """
        INSERT INTO recent_entries (
            shortcut_created_date, target_path_key, target_path,
            display_name, display_name_key, target_kind, extension,
            shortcut_path, shortcut_created_at, shortcut_modified_at,
            link_description, link_working_directory, link_arguments, link_hotkey,
            link_created_at, link_modified_at, link_accessed_at,
            icon_source_path, icon_index,
            last_used_at, last_used_date, last_synced_at, link_state,
            target_visible)
        VALUES ($shortcutCreatedDate, $targetPathKey, $targetPath,
                $displayName, $displayNameKey, $targetKind, $extension,
                $shortcutPath, $shortcutCreatedAt, $shortcutModifiedAt,
                $linkDescription, $linkWorkingDirectory, $linkArguments, $linkHotkey,
                $linkCreatedAt, $linkModifiedAt, $linkAccessedAt,
                $iconSourcePath, $iconIndex,
                $lastUsedAt, $lastUsedDate, $lastSyncedAt, $linkState,
                -- インポートで入る行にも既存の指定を効かせる。
                -- CSV に非表示は含めない。指定は DB 側の情報で、持ち出す対象ではない。
                (SELECT CASE WHEN EXISTS (
                     SELECT 1 FROM hidden_rules AS r
                     WHERE r.path_key = $targetPathKey
                        OR (r.scope = 1
                            AND substr($targetPathKey, 1, length(r.path_prefix)) = r.path_prefix)
                 ) THEN 0 ELSE 1 END))
        ON CONFLICT (shortcut_created_date, target_path_key) DO UPDATE SET
            target_path            = excluded.target_path,
            display_name           = excluded.display_name,
            display_name_key       = excluded.display_name_key,
            target_kind            = excluded.target_kind,
            extension              = excluded.extension,
            shortcut_path          = excluded.shortcut_path,
            shortcut_modified_at   = excluded.shortcut_modified_at,
            link_description       = excluded.link_description,
            link_working_directory = excluded.link_working_directory,
            link_arguments         = excluded.link_arguments,
            link_hotkey            = excluded.link_hotkey,
            link_created_at        = excluded.link_created_at,
            link_modified_at       = excluded.link_modified_at,
            link_accessed_at       = excluded.link_accessed_at,
            icon_source_path       = excluded.icon_source_path,
            icon_index             = excluded.icon_index,
            last_used_at           = excluded.last_used_at,
            last_used_date         = excluded.last_used_date,
            last_synced_at         = excluded.last_synced_at,
            link_state             = excluded.link_state;
        """;

    private readonly WriteQueue _writeQueue;

    public CsvImportApplier(WriteQueue writeQueue) =>
        _writeQueue = writeQueue ?? throw new ArgumentNullException(nameof(writeQueue));

    /// <param name="parsed">検証済みの解析結果。エラーがあってはならない。</param>
    /// <param name="progress">処理済みの行数を <see cref="ProgressInterval"/> 行ごとに通知する。</param>
    public Task<CsvImportOutcome> ApplyAsync(
        CsvImportResult parsed,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parsed);

        if (!parsed.IsValid)
        {
            throw new RepositoryException("検証に失敗した CSV は反映できません。");
        }

        return _writeQueue.EnqueueAsync(
            (connection, ct) => Apply(connection, parsed, progress, ct),
            cancellationToken);
    }

    private static CsvImportOutcome Apply(
        SqliteConnection connection,
        CsvImportResult parsed,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        var added = 0;
        var updated = 0;
        var processed = 0;

        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = ImportUpsertSql;
        SqliteRecentEntryRepository.PrepareUpsertParameters(command);

        foreach (var row in parsed.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var existing = SqliteRecentEntryRepository.Find(
                connection, row.Entry.ShortcutCreatedDate, row.Entry.TargetPathKey);

            var entry = existing is null
                ? row.Entry
                : Merge(existing, row.Entry, parsed.PresentColumns);

            SqliteRecentEntryRepository.BindUpsertParameters(command, entry);
            command.ExecuteNonQuery();

            if (existing is null)
            {
                added++;
            }
            else
            {
                updated++;
            }

            if (++processed % ProgressInterval == 0)
            {
                progress?.Report(processed);
            }
        }

        transaction.Commit();
        progress?.Report(processed);

        return new CsvImportOutcome(added, updated);
    }

    /// <summary>
    /// 既存行に、CSV のヘッダに存在した列だけを上書きする。
    /// </summary>
    /// <remarks>
    /// ヘッダに列が無い場合のみ「省略」とし、既存値を保持する。
    /// ヘッダにあって値が空の場合は、<paramref name="imported"/> 側に既定値が入っているのでそれで上書きする。
    /// </remarks>
    internal static RecentEntry Merge(
        RecentEntry existing,
        RecentEntry imported,
        ImmutableHashSet<string> presentColumns)
    {
        var merged = existing with
        {
            // 突合キーは一致しているため、そのまま維持する。
            ShortcutPath = Pick(CsvFormat.ShortcutPath, imported.ShortcutPath, existing.ShortcutPath),
            TargetPath = Pick(CsvFormat.TargetPath, imported.TargetPath, existing.TargetPath),
            DisplayName = Pick(CsvFormat.DisplayName, imported.DisplayName, existing.DisplayName),
            TargetKind = Pick(CsvFormat.TargetKind, imported.TargetKind, existing.TargetKind),
            Extension = Pick(CsvFormat.Extension, imported.Extension, existing.Extension),
            ShortcutModifiedAt = Pick(CsvFormat.ShortcutModifiedAt, imported.ShortcutModifiedAt, existing.ShortcutModifiedAt),
            LinkDescription = Pick(CsvFormat.LinkDescription, imported.LinkDescription, existing.LinkDescription),
            LinkWorkingDirectory = Pick(CsvFormat.LinkWorkingDirectory, imported.LinkWorkingDirectory, existing.LinkWorkingDirectory),
            LinkArguments = Pick(CsvFormat.LinkArguments, imported.LinkArguments, existing.LinkArguments),
            LinkHotkey = Pick(CsvFormat.LinkHotkey, imported.LinkHotkey, existing.LinkHotkey),
            LinkCreatedAt = Pick(CsvFormat.LinkCreatedAt, imported.LinkCreatedAt, existing.LinkCreatedAt),
            LinkModifiedAt = Pick(CsvFormat.LinkModifiedAt, imported.LinkModifiedAt, existing.LinkModifiedAt),
            LinkAccessedAt = Pick(CsvFormat.LinkAccessedAt, imported.LinkAccessedAt, existing.LinkAccessedAt),
            IconSourcePath = Pick(CsvFormat.IconSourcePath, imported.IconSourcePath, existing.IconSourcePath),
            IconIndex = Pick(CsvFormat.IconIndex, imported.IconIndex, existing.IconIndex),
            LastUsedAt = Pick(CsvFormat.LastUsedAt, imported.LastUsedAt, existing.LastUsedAt),
            LastSyncedAt = Pick(CsvFormat.LastSyncedAt, imported.LastSyncedAt, existing.LastSyncedAt),
            LinkState = Pick(CsvFormat.LinkState, imported.LinkState, existing.LinkState),
        };

        // 派生列は必ず再計算する（CSV には出力しないため）。
        return RecentEntryFactory.WithDerived(merged);

        T Pick<T>(string column, T fromCsv, T fromDatabase) =>
            presentColumns.Contains(column) ? fromCsv : fromDatabase;
    }
}
