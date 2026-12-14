using System.Globalization;
using Spellbook.Core.Time;
using Xunit;

namespace Spellbook.Core.Tests.Time;

/// <summary>日時表現に対する単体テスト。</summary>
public sealed class TimestampsTests
{
    [Fact]
    public void Format_ProducesFixedLengthString()
    {
        var value = new DateTimeOffset(2026, 8, 9, 13, 12, 33, 120, TimeSpan.FromHours(9));

        var text = Timestamps.Format(value);

        Assert.Equal("2026-08-09T13:12:33.120+09:00", text);
        Assert.Equal(Timestamps.StorageLength, text.Length);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(14)]
    public void Format_IsAlwaysFixedLength(int offsetHours)
    {
        var value = new DateTimeOffset(2026, 1, 2, 3, 4, 5, 6, TimeSpan.FromHours(offsetHours));

        Assert.Equal(Timestamps.StorageLength, Timestamps.Format(value).Length);
    }

    [Fact]
    public void Format_IsIndependentOfCurrentCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            // 和暦を使うカルチャでも格納形式は変わらないこと。
            CultureInfo.CurrentCulture = new CultureInfo("ja-JP-u-ca-japanese");
            var value = new DateTimeOffset(2026, 8, 9, 13, 12, 33, 120, TimeSpan.FromHours(9));

            Assert.Equal("2026-08-09T13:12:33.120+09:00", Timestamps.Format(value));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void FormatForDisplay_UsesFixedWidthFormat()
    {
        var value = new DateTimeOffset(2026, 8, 9, 3, 4, 33, 120, TimeSpan.FromHours(9));

        var text = Timestamps.FormatForDisplay(value);

        // 桁が揃わないと一覧でパスの開始位置がずれる。
        Assert.Equal("2026-08-09 03:04", text);
        Assert.Equal(16, text.Length);
    }

    [Fact]
    public void FormatForDisplay_DoesNotConvertTimeZone()
    {
        // 保持している値をそのまま出す。
        var value = new DateTimeOffset(2026, 8, 9, 13, 12, 33, 120, TimeSpan.FromHours(-5));

        Assert.Equal("2026-08-09 13:12", Timestamps.FormatForDisplay(value));
    }

    [Fact]
    public void FormatForDisplay_IsIndependentOfCurrentCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ja-JP-u-ca-japanese");
            var value = new DateTimeOffset(2026, 8, 9, 13, 12, 33, 120, TimeSpan.FromHours(9));

            Assert.Equal("2026-08-09 13:12", Timestamps.FormatForDisplay(value));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void FormatAndParse_RoundTrip()
    {
        var value = new DateTimeOffset(2026, 8, 9, 13, 12, 33, 120, TimeSpan.FromHours(9));

        var roundTripped = Timestamps.Parse(Timestamps.Format(value));

        Assert.Equal(value, roundTripped);
        Assert.Equal(value.Offset, roundTripped.Offset);
    }

    [Fact]
    public void Format_TruncatesSubMillisecondTicks()
    {
        var value = new DateTimeOffset(2026, 8, 9, 13, 12, 33, 120, TimeSpan.FromHours(9)).AddTicks(9999);

        var roundTripped = Timestamps.Parse(Timestamps.Format(value));

        Assert.Equal(Timestamps.TruncateToMilliseconds(value), roundTripped);
    }

    [Fact]
    public void LexicographicOrder_MatchesChronologicalOrder()
    {
        var offset = TimeSpan.FromHours(9);
        var values = new[]
        {
            new DateTimeOffset(2025, 12, 31, 23, 59, 59, 999, offset),
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, 0, offset),
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, 1, offset),
            new DateTimeOffset(2026, 8, 9, 13, 12, 33, 120, offset),
            new DateTimeOffset(2026, 8, 9, 13, 12, 33, 121, offset),
        };

        for (var i = 1; i < values.Length; i++)
        {
            var previous = Timestamps.Format(values[i - 1]);
            var current = Timestamps.Format(values[i]);

            Assert.True(values[i - 1] < values[i]);
            Assert.True(string.CompareOrdinal(previous, current) < 0, $"{previous} < {current}");
        }
    }

    [Theory]
    [InlineData("2026-08-09T13:12:33.120")]      // オフセットなし
    [InlineData("2026-08-09 13:12:33.120+09:00")] // 空白区切り
    [InlineData("2026/08/09T13:12:33.120+09:00")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParse_RejectsNonStorageFormats(string? text) =>
        Assert.False(Timestamps.TryParse(text, out _));

    [Fact]
    public void TryParseFlexible_AcceptsCsvVariants()
    {
        // CSV で受け付ける 3 種類の別表現。
        Assert.True(Timestamps.TryParseFlexible("2026-08-09T13:12:33+09:00", out var noMilliseconds));
        Assert.True(Timestamps.TryParseFlexible("2026-08-09 13:12:33.120+09:00", out var spaceSeparated));
        Assert.True(Timestamps.TryParseFlexible("2026-08-09T04:12:33.120Z", out var utc));

        Assert.Equal(new DateTimeOffset(2026, 8, 9, 13, 12, 33, 0, TimeSpan.FromHours(9)), noMilliseconds);
        Assert.Equal(new DateTimeOffset(2026, 8, 9, 13, 12, 33, 120, TimeSpan.FromHours(9)), spaceSeparated);
        Assert.Equal(new DateTimeOffset(2026, 8, 9, 4, 12, 33, 120, TimeSpan.Zero), utc);
    }

    [Fact]
    public void TryParseFlexible_TreatsMissingOffsetAsLocal()
    {
        Assert.True(Timestamps.TryParseFlexible("2026-08-09T13:12:33.120", out var value));

        var expectedOffset = TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 8, 9, 13, 12, 33));
        Assert.Equal(expectedOffset, value.Offset);
        Assert.Equal(new DateTime(2026, 8, 9, 13, 12, 33, 120), value.DateTime);
    }

    [Theory]
    [InlineData("not a date")]
    [InlineData("2026-13-01T00:00:00.000+09:00")]
    [InlineData("")]
    public void TryParseFlexible_RejectsInvalid(string text) =>
        Assert.False(Timestamps.TryParseFlexible(text, out _));

    [Fact]
    public void ToDateKey_UsesLocalDatePartWithoutConversion()
    {
        // 値そのものがローカル日時 + オフセットのため、タイムゾーン変換をしない。
        var value = new DateTimeOffset(2026, 8, 9, 0, 30, 0, TimeSpan.FromHours(9));

        Assert.Equal(20260809, Timestamps.ToDateKey(value));
    }

    [Fact]
    public void ToDateKey_FromDateOnly() =>
        Assert.Equal(20260809, Timestamps.ToDateKey(new DateOnly(2026, 8, 9)));

    [Theory]
    [InlineData(20260809, 2026, 8, 9)]
    [InlineData(20240229, 2024, 2, 29)]
    public void TryFromDateKey_AcceptsValidDates(int key, int year, int month, int day)
    {
        Assert.True(Timestamps.TryFromDateKey(key, out var value));
        Assert.Equal(new DateOnly(year, month, day), value);
    }

    [Theory]
    [InlineData(20260230)] // 2 月 30 日
    [InlineData(20250229)] // 平年の 2 月 29 日
    [InlineData(20261301)] // 13 月
    [InlineData(20260800)] // 0 日
    [InlineData(0)]
    [InlineData(-1)]
    public void TryFromDateKey_RejectsInvalidDates(int key) =>
        Assert.False(Timestamps.TryFromDateKey(key, out _));
}
