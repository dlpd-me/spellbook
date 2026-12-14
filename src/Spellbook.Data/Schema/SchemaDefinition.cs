namespace Spellbook.Data.Schema;

/// <summary>
/// スキーマの DDL。
/// </summary>
public static class SchemaDefinition
{
    /// <summary>
    /// 現在のスキーマ版。
    /// </summary>
    /// <remarks>
    /// 版 2 で非表示（<c>hidden_rules</c> と <c>target_visible</c>）を足した。
    /// 版 3 でアプリ一覧（<c>app_entries</c>）を足した。
    /// 版 4 で絞り込みの別名（<c>exe_name_key</c>）を足した。
    /// 版 5 でお気に入り（<c>favorites</c>）を足した。
    /// </remarks>
    public const int CurrentVersion = 5;

    /// <summary><c>app_meta</c> に冗長保持する版番号のキー。</summary>
    public const string SchemaVersionKey = "schema_version";

    public const string LastFullScanAtKey = "last_full_scan_at";

    public const string LastFullScanResultKey = "last_full_scan_result";

    /// <summary>
    /// 版 1 のスキーマ。<c>id</c> に <c>AUTOINCREMENT</c> は付けない。
    /// </summary>
    /// <remarks>
    /// <c>AUTOINCREMENT</c> は <c>sqlite_sequence</c> テーブルを作るだけで利点がない。
    /// <c>id INTEGER PRIMARY KEY</c> は rowid の別名になる。
    /// </remarks>
    public const string CreateVersion1 =
        """
        CREATE TABLE recent_entries (
            id                     INTEGER PRIMARY KEY,

            -- 一意キー
            shortcut_created_date  INTEGER NOT NULL,
            target_path_key        TEXT    NOT NULL,

            -- 対象
            target_path            TEXT    NOT NULL,
            display_name           TEXT    NOT NULL,
            display_name_key       TEXT    NOT NULL,
            target_kind            INTEGER NOT NULL,
            extension              TEXT    NOT NULL DEFAULT '',

            -- ショートカットファイル自身
            shortcut_path          TEXT    NOT NULL,
            shortcut_created_at    TEXT    NOT NULL,
            shortcut_modified_at   TEXT    NOT NULL,

            -- .lnk の内部データ
            link_description       TEXT    NOT NULL DEFAULT '',
            link_working_directory TEXT    NOT NULL DEFAULT '',
            link_arguments         TEXT    NOT NULL DEFAULT '',
            link_hotkey            INTEGER NOT NULL DEFAULT 0,
            link_created_at        TEXT,
            link_modified_at       TEXT,
            link_accessed_at       TEXT,

            -- 派生値・運用列
            icon_source_path       TEXT    NOT NULL DEFAULT '',
            icon_index             INTEGER NOT NULL DEFAULT 0,
            last_used_at           TEXT    NOT NULL,
            last_used_date         INTEGER NOT NULL,
            last_synced_at         TEXT    NOT NULL,
            link_state             INTEGER NOT NULL DEFAULT 0
        );

        CREATE UNIQUE INDEX ux_recent_entries_identity
            ON recent_entries (shortcut_created_date, target_path_key);

        CREATE INDEX ix_recent_entries_last_used
            ON recent_entries (last_used_at DESC, target_path_key);

        CREATE INDEX ix_recent_entries_path_key
            ON recent_entries (target_path_key);

        CREATE INDEX ix_recent_entries_filter
            ON recent_entries (target_kind, extension, last_used_date);

        CREATE TABLE app_meta (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        """;

    /// <summary>
    /// 版 1 → 版 2。非表示の指定（<c>hidden_rules</c>）と写しの列を足す。
    /// </summary>
    /// <remarks>
    /// <para>
    /// この repo で最初に走る移行。<c>ADD COLUMN</c> に既定値を付けるので既存行は表示のまま移り、
    /// <c>hidden_rules</c> は空で始まるため塗り直しも要らない。
    /// **移行の中でファイルアクセスも全件走査も起こさない。**
    /// </para>
    /// <para>
    /// <c>path_prefix</c> は前方一致に使う接頭辞。<c>LIKE</c> を使わないのは、
    /// パスに含まれる <c>_</c> や <c>%</c> がメタ文字として効いてしまうため。
    /// </para>
    /// </remarks>
    public const string CreateVersion2 =
        """
        CREATE TABLE hidden_rules (
            id          INTEGER PRIMARY KEY,
            path_key    TEXT    NOT NULL,
            path        TEXT    NOT NULL,
            path_prefix TEXT    NOT NULL,
            scope       INTEGER NOT NULL,
            created_at  TEXT    NOT NULL
        );

        CREATE UNIQUE INDEX ux_hidden_rules_identity
            ON hidden_rules (path_key, scope);

        ALTER TABLE recent_entries
            ADD COLUMN target_visible INTEGER NOT NULL DEFAULT 1;
        """;

    /// <summary>
    /// 版 2 → 版 3。アプリ一覧（<c>app_entries</c>）を足す。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **空のテーブルを作るだけで、移行の中で AppFolder を走査しない。**中身は移行後の初回の
    /// 走査（起動時）で入る。移行は 1 トランザクションで完結する必要があるのに対し、
    /// AppFolder の走査は Shell への問い合わせで時間が読めず、失敗もし得るため。
    /// </para>
    /// <para>
    /// 既存のテーブルには一切触らない。移行直後にアプリ一覧が空になる状態は、
    /// 要件が既に「走査が一度も完了していない場合」として定めている。
    /// </para>
    /// </remarks>
    public const string CreateVersion3 =
        """
        CREATE TABLE app_entries (
            id               INTEGER PRIMARY KEY,
            parsing_key      TEXT    NOT NULL,
            parsing_name     TEXT    NOT NULL,
            display_name     TEXT    NOT NULL,
            display_name_key TEXT    NOT NULL,
            target_path      TEXT    NOT NULL DEFAULT '',
            icon_source_path TEXT    NOT NULL DEFAULT '',
            icon_index       INTEGER NOT NULL DEFAULT 0,
            launch_count     INTEGER NOT NULL DEFAULT 0,
            last_synced_at   TEXT    NOT NULL
        );

        CREATE UNIQUE INDEX ux_app_entries_identity
            ON app_entries (parsing_key);

        CREATE INDEX ix_app_entries_order
            ON app_entries (launch_count DESC, display_name_key);
        """;

    /// <summary>
    /// 版 3 → 版 4。絞り込みの別名（実行ファイル名）を足す。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 列を足すだけ。**既存の行は空文字のまま移り、次の走査で埋まる。**移行の中で
    /// AppFolder を走査しないのは版 3 と同じ理由（Shell への問い合わせは時間が読めない）。
    /// </para>
    /// <para>
    /// 埋まるまでの間は表示名だけで絞り込まれる。版 3 の時点の動作に戻るだけで、
    /// 壊れた状態にはならない。走査は起動のたびに走るので、次の起動で解消する。
    /// </para>
    /// </remarks>
    public const string CreateVersion4 =
        """
        ALTER TABLE app_entries
            ADD COLUMN exe_name_key TEXT NOT NULL DEFAULT '';
        """;

    /// <summary>
    /// 版 4 → 版 5。お気に入り（<c>favorites</c>）を足す。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **空のテーブルを作るだけ。**既存のテーブルには一切触らない。お気に入りは利用者が
    /// 1 件ずつ登録するもので、移行時に埋める元データが存在しない。ファイルアクセスも
    /// 全件走査も起こらない。
    /// </para>
    /// <para>
    /// **一意キーを置かない。**同じ対象パスを表示名違いで何件でも登録できる（要件）。
    /// </para>
    /// <para>
    /// <c>tags</c> / <c>tags_key</c> は区切り文字で詰めた 1 列。**前後にも区切りを
    /// 置く**ので、<c>instr</c> の完全一致で当てられる。空のときは空文字にする
    /// （区切りだけを入れると「タグが 1 つある」と見分けが付かない）。
    /// </para>
    /// </remarks>
    public const string CreateVersion5 =
        """
        CREATE TABLE favorites (
            id               INTEGER PRIMARY KEY,
            display_name     TEXT    NOT NULL,
            display_name_key TEXT    NOT NULL,
            target_path      TEXT    NOT NULL,
            target_path_key  TEXT    NOT NULL,
            target_kind      INTEGER NOT NULL,
            tags             TEXT    NOT NULL DEFAULT '',
            tags_key         TEXT    NOT NULL DEFAULT '',
            sort_order       INTEGER NOT NULL,
            is_missing       INTEGER NOT NULL DEFAULT 0
        );

        CREATE INDEX ix_favorites_order
            ON favorites (sort_order);
        """;
}
