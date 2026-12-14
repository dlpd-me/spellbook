using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Spellbook.Core.Time;

/// <summary>
/// 日時と日付の相互変換。
/// </summary>
/// <remarks>
/// 格納・読み出しはライブラリの既定変換に任せず、ここで明示的に行う。
/// 既定書式に依存すると、版が変わったときに既存 DB を読めなくなるため。
/// </remarks>
public static class Timestamps
{
    /// <summary>日時列（<c>*_at</c>）の格納形式。固定長 29 文字。</summary>
    public const string StorageFormat = "yyyy-MM-ddTHH:mm:ss.fffzzz";

    /// <summary>結果一覧に出す最終アクセス日時の書式。固定長 16 文字。</summary>
    public const string DisplayFormat = "yyyy-MM-dd HH:mm";

    /// <summary>
    /// 詳細パネルに出す日時の書式。固定長 19 文字。
    /// </summary>
    /// <remarks>
    /// 一覧より 1 段細かく、秒まで出す。パネルが出すのは対象ファイルそのものの日時で、
    /// エクスプローラーのプロパティと突き合わせる使い方をするため、分止めだと比べられない。
    /// </remarks>
    public const string DetailFormat = "yyyy-MM-dd HH:mm:ss";

    /// <summary>格納形式の文字数。辞書順比較が時刻順比較と一致する前提を支える。</summary>
    public const int StorageLength = 29;

    /// <summary>
    /// インポートで受け付ける日時の書式。オフセットありを先に試す。
    /// </summary>
    private static readonly string[] OffsetFormats =
    [
        "yyyy-MM-ddTHH:mm:ss.fffzzz",
        "yyyy-MM-ddTHH:mm:sszzz",
        "yyyy-MM-dd HH:mm:ss.fffzzz",
        "yyyy-MM-dd HH:mm:sszzz",
        "yyyy-MM-ddTHH:mm:ss.fffZ",
        "yyyy-MM-ddTHH:mm:ssZ",
        "yyyy-MM-dd HH:mm:ss.fffZ",
        "yyyy-MM-dd HH:mm:ssZ",
    ];

    /// <summary>
    /// オフセットを持たない書式。端末のローカルタイムゾーンとみなす。
    /// </summary>
    private static readonly string[] LocalFormats =
    [
        "yyyy-MM-ddTHH:mm:ss.fff",
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-dd HH:mm:ss.fff",
        "yyyy-MM-dd HH:mm:ss",
    ];

    /// <summary>日時を格納形式の文字列にする。ミリ秒は 3 桁へ切り捨てる。</summary>
    public static string Format(DateTimeOffset value) =>
        value.ToString(StorageFormat, CultureInfo.InvariantCulture);

    /// <summary>日時を結果一覧の表示用文字列にする。</summary>
    /// <remarks>
    /// **タイムゾーン変換をしない。**保持している値そのものが「ローカル日時 + オフセット」であり
    /// 、`/date` の絞り込みも変換せずに日付部分を使う（<see cref="ToDateKey(DateTimeOffset)"/>）。
    /// ここで変換すると、絞り込みに一致した行が別の日付で表示されうる。
    /// 桁を揃えるため、カルチャに依らない書式で固定する。
    /// </remarks>
    public static string FormatForDisplay(DateTimeOffset value) =>
        value.ToString(DisplayFormat, CultureInfo.InvariantCulture);

    /// <summary>格納形式の文字列を厳密に解析する。DB から読み出すときに使う。</summary>
    public static bool TryParse(string? text, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        return DateTimeOffset.TryParseExact(
            text,
            StorageFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out value);
    }

    /// <summary>格納形式の文字列を解析する。失敗したら例外を投げる。</summary>
    public static DateTimeOffset Parse(string text) =>
        TryParse(text, out var value)
            ? value
            : throw new FormatException($"日時の書式が不正です: '{text}'");

    /// <summary>
    /// CSV インポートで受け付ける書式群で解析する。
    /// UTC 表記とオフセットなしは端末のローカル時刻へ変換する。
    /// </summary>
    public static bool TryParseFlexible(string? text, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();

        if (DateTimeOffset.TryParseExact(
                trimmed,
                OffsetFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed))
        {
            value = TruncateToMilliseconds(parsed.ToLocalTime());
            return true;
        }

        if (DateTime.TryParseExact(
                trimmed,
                LocalFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var local))
        {
            value = TruncateToMilliseconds(
                new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local)));
            return true;
        }

        return false;
    }

    /// <summary>ミリ秒未満を切り捨てる。格納形式との往復で値が一致するようにする。</summary>
    public static DateTimeOffset TruncateToMilliseconds(DateTimeOffset value)
    {
        var remainder = value.Ticks % TimeSpan.TicksPerMillisecond;
        return remainder == 0 ? value : value.AddTicks(-remainder);
    }

    /// <summary>日時のローカル日付を <c>YYYYMMDD</c> の整数にする。</summary>
    /// <remarks>
    /// 値そのものが「ローカル日時 + オフセット」で保持されているため、
    /// タイムゾーン変換をせずに日付部分をそのまま使う。
    /// </remarks>
    public static int ToDateKey(DateTimeOffset value) =>
        (value.Year * 10000) + (value.Month * 100) + value.Day;

    /// <summary><see cref="DateOnly"/> を <c>YYYYMMDD</c> の整数にする。</summary>
    public static int ToDateKey(DateOnly value) =>
        (value.Year * 10000) + (value.Month * 100) + value.Day;

    /// <summary><c>YYYYMMDD</c> の整数を <see cref="DateOnly"/> にする。暦上存在しない日付は失敗する。</summary>
    public static bool TryFromDateKey(int dateKey, [NotNullWhen(true)] out DateOnly? value)
    {
        value = null;
        if (dateKey is < 10000101 or > 99991231)
        {
            return false;
        }

        var year = dateKey / 10000;
        var month = dateKey / 100 % 100;
        var day = dateKey % 100;

        if (month is < 1 or > 12)
        {
            return false;
        }

        if (day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        value = new DateOnly(year, month, day);
        return true;
    }
}
