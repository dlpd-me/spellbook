namespace Spellbook.Core.Csv;

/// <summary>検証エラーの種類。</summary>
public enum CsvValidationErrorKind
{
    /// <summary>必須列がヘッダにない。</summary>
    MissingRequiredColumn,

    /// <summary>必須列の値が空。</summary>
    MissingRequiredValue,

    /// <summary>日付・日時の解析に失敗。</summary>
    InvalidDateFormat,

    /// <summary><c>target_kind</c> / <c>link_state</c> が既定値以外。</summary>
    InvalidEnumValue,

    /// <summary><c>icon_index</c> / <c>link_hotkey</c> が整数でない。</summary>
    InvalidInteger,

    /// <summary>引用符の不整合、列数の不一致。</summary>
    MalformedCsv,

    /// <summary>CSV 内で突合キーが重複。</summary>
    DuplicateIdentity,

    /// <summary>行数が上限を超えた。</summary>
    TooManyRows,
}

/// <summary>1 件の検証エラー。</summary>
/// <param name="Kind">種類。</param>
/// <param name="LineNumber">CSV の行番号（1 起点。ヘッダが 1 行目）。特定できない場合は 0。</param>
/// <param name="ColumnName">対象の列名。列に紐づかない場合は <c>null</c>。</param>
/// <param name="Detail">利用者へ示す補足。</param>
public sealed record CsvValidationError(
    CsvValidationErrorKind Kind,
    int LineNumber,
    string? ColumnName,
    string Detail);
