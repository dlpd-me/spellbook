using Spellbook.Core.Domain;
using Xunit;

namespace Spellbook.Core.Tests.Domain;

/// <summary>タグの詰め方と照合語。</summary>
public sealed class FavoriteTagsTests
{
    private const char US = FavoriteTags.Separator;

    [Fact]
    public void Pack_WrapsEachTagWithSeparators()
    {
        // **前後にも区切りを置く。**instr の完全一致が成り立つ条件。
        var (display, key) = FavoriteTags.Pack(["経理", "2026"]);

        Assert.Equal($"{US}経理{US}2026{US}", display);
        Assert.Equal($"{US}経理{US}2026{US}", key);
    }

    [Fact]
    public void Pack_WithoutTags_ReturnsEmpty()
    {
        // **区切りだけの文字列は作らない。**作ると「中身が空のタグが 1 つ」と見分けが付かない。
        Assert.Equal((string.Empty, string.Empty), FavoriteTags.Pack(null));
        Assert.Equal((string.Empty, string.Empty), FavoriteTags.Pack([]));
        Assert.Equal((string.Empty, string.Empty), FavoriteTags.Pack(["", "   "]));
    }

    [Fact]
    public void Pack_FoldsCaseForTheKeyButKeepsTheOriginal()
    {
        var (display, key) = FavoriteTags.Pack(["Excel"]);

        Assert.Equal($"{US}Excel{US}", display);
        Assert.Equal($"{US}excel{US}", key);
    }

    [Fact]
    public void Pack_DropsDuplicatesIgnoringCase()
    {
        // 重複の判定は正規化した値で行う（要件）。残すのは先に現れたほう。
        var (display, _) = FavoriteTags.Pack(["Excel", "excel", "EXCEL"]);

        Assert.Equal($"{US}Excel{US}", display);
    }

    [Fact]
    public void Pack_KeepsDifferentTagsThatOnlyLookAlike()
    {
        // 「経理」と「経理部」は別物。まとめない。
        var (display, _) = FavoriteTags.Pack(["経理", "経理部"]);

        Assert.Equal($"{US}経理{US}経理部{US}", display);
    }

    [Fact]
    public void Pack_StripsTheSeparatorFromInput()
    {
        // **貼り付けた文字列に紛れ込むと列の構造が壊れる。**
        var (display, _) = FavoriteTags.Pack([$"経{US}理"]);

        Assert.Equal($"{US}経理{US}", display);
    }

    [Fact]
    public void Pack_TrimsSurroundingWhitespace()
    {
        var (display, _) = FavoriteTags.Pack(["  経理  "]);

        Assert.Equal($"{US}経理{US}", display);
    }

    [Fact]
    public void Sanitize_TruncatesOverlongTags()
    {
        // 上限が無いと貼り付け 1 回で列が肥大する。
        var sanitized = FavoriteTags.Sanitize(new string('あ', FavoriteTags.MaxTagLength + 10));

        Assert.Equal(FavoriteTags.MaxTagLength, sanitized?.Length);
    }

    [Fact]
    public void Sanitize_RejectsWhitespaceOnly()
    {
        Assert.Null(FavoriteTags.Sanitize(null));
        Assert.Null(FavoriteTags.Sanitize("   "));
        Assert.Null(FavoriteTags.Sanitize(US.ToString()));
    }

    [Fact]
    public void Unpack_RoundTripsPack()
    {
        var (display, _) = FavoriteTags.Pack(["経理", "2026"]);

        Assert.Equal(["経理", "2026"], FavoriteTags.Unpack(display));
    }

    [Fact]
    public void Unpack_OfEmptyIsEmpty()
    {
        Assert.Empty(FavoriteTags.Unpack(null));
        Assert.Empty(FavoriteTags.Unpack(string.Empty));
    }

    [Fact]
    public void ToMatchKey_MatchesTheWholeTagOnly()
    {
        // **これが `#経理` を「経理部」に当てないための仕掛け。**
        var packed = FavoriteTags.Pack(["経理部", "2026"]).Key;

        Assert.DoesNotContain(FavoriteTags.ToMatchKey("経理")!, packed, StringComparison.Ordinal);
        Assert.Contains(FavoriteTags.ToMatchKey("経理部")!, packed, StringComparison.Ordinal);
    }

    [Fact]
    public void ToMatchKey_IgnoresCase()
    {
        var packed = FavoriteTags.Pack(["Excel"]).Key;

        Assert.Contains(FavoriteTags.ToMatchKey("EXCEL")!, packed, StringComparison.Ordinal);
    }

    [Fact]
    public void ToMatchKey_OfNothingIsNull()
    {
        Assert.Null(FavoriteTags.ToMatchKey(null));
        Assert.Null(FavoriteTags.ToMatchKey("  "));
    }
}
