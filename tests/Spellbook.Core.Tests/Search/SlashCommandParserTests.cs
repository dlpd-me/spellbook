using Spellbook.Core.Search;
using Xunit;

namespace Spellbook.Core.Tests.Search;

/// <summary>スラッシュコマンドの文法に対する単体テスト。</summary>
public sealed class SlashCommandParserTests
{
    private static SearchQuery ParseOk(string input)
    {
        var result = SlashCommandParser.Parse(input);
        Assert.True(result.IsSearch, $"想定外の結果: {result.Outcome} / {result.Error}");
        return result.Query;
    }

    /// <summary>検索語を読みやすい形（前後の % を外したパターン）で取り出す。</summary>
    private static string[] Terms(SearchQuery query) =>
        [.. query.Terms.Select(t => t.Pattern.Trim('%'))];

    /// <summary>除外語だけを取り出す。</summary>
    private static string[] Excluded(SearchQuery query) =>
        [.. query.Terms.Where(t => t.IsExcluded).Select(t => t.Pattern.Trim('%'))];

    private static ParseErrorKind ParseError(string input)
    {
        var result = SlashCommandParser.Parse(input);
        Assert.Equal(ParseOutcome.Error, result.Outcome);
        return result.Error;
    }

    // ---- 正常系 ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void EmptyInput_ProducesEmptyQuery(string? input)
    {
        var query = ParseOk(input!);

        Assert.Equal(TargetKindFilter.Any, query.Kind);
        Assert.Null(query.Extension);
        Assert.Null(query.AccessedFrom);
        Assert.Empty(query.Terms);
    }

    [Fact]
    public void Terms_AreNormalizedAndSplitOnWhitespace()
    {
        var query = ParseOk("Report  Draft\tFinal");

        Assert.Equal(["report", "draft", "final"], Terms(query));
    }

    [Fact]
    public void QuotedTerm_KeepsSpaces()
    {
        var query = ParseOk("\"月次 報告\" 2026");

        Assert.Equal(["月次 報告", "2026"], Terms(query));
    }

    [Fact]
    public void QuotedTerm_DoubledQuoteBecomesSingle()
    {
        var query = ParseOk("\"say \"\"hi\"\"\"");

        Assert.Equal(["say \"hi\""], Terms(query));
    }

    [Theory]
    [InlineData("/file", TargetKindFilter.FileOnly)]
    [InlineData("/FILE", TargetKindFilter.FileOnly)]
    [InlineData("/folder", TargetKindFilter.FolderOnly)]
    [InlineData("/Folder", TargetKindFilter.FolderOnly)]
    public void KindCommand_IsCaseInsensitive(string input, TargetKindFilter expected) =>
        Assert.Equal(expected, ParseOk(input).Kind);

    [Fact]
    public void TypeCommand_SetsExtensionAndLeavesKindAny()
    {
        // /type では Kind を FileOnly へ強制しない。
        var query = ParseOk("/type PDF 見積");

        Assert.Equal("pdf", query.Extension);
        Assert.Equal(TargetKindFilter.Any, query.Kind);
        Assert.Equal(["見積"], Terms(query));
    }

    [Fact]
    public void DateCommand_SingleDateSetsBothEnds()
    {
        var query = ParseOk("/d 20260809");

        Assert.Equal(new DateOnly(2026, 8, 9), query.AccessedFrom);
        Assert.Equal(new DateOnly(2026, 8, 9), query.AccessedTo);
    }

    [Fact]
    public void DateCommand_RangeIsInclusive()
    {
        var query = ParseOk("/d 20260801-20260809");

        Assert.Equal(new DateOnly(2026, 8, 1), query.AccessedFrom);
        Assert.Equal(new DateOnly(2026, 8, 9), query.AccessedTo);
    }

    [Fact]
    public void KindAndDate_CanBeCombinedInEitherOrder()
    {
        var kindFirst = ParseOk("/file /d 20260809 memo");
        var dateFirst = ParseOk("/d 20260809 /file memo");

        Assert.Equal(TargetKindFilter.FileOnly, kindFirst.Kind);
        Assert.Equal(TargetKindFilter.FileOnly, dateFirst.Kind);
        Assert.Equal(kindFirst.AccessedFrom, dateFirst.AccessedFrom);
        Assert.Equal(["memo"], Terms(kindFirst));
        Assert.Equal(["memo"], Terms(dateFirst));
    }

    [Fact]
    public void TypeAndDate_CanBeCombined()
    {
        var query = ParseOk("/type xlsx /d 20260801-20260809");

        Assert.Equal("xlsx", query.Extension);
        Assert.Equal(new DateOnly(2026, 8, 1), query.AccessedFrom);
    }

    [Fact]
    public void CommandInsideTerms_IsTreatedAsTerm()
    {
        // コマンドは入力の先頭にのみ置ける。
        var query = ParseOk("memo /file");

        Assert.Equal(TargetKindFilter.Any, query.Kind);
        Assert.Equal(["memo", "/file"], Terms(query));
    }

    [Fact]
    public void QuotedCommandLikeToken_IsTreatedAsTerm()
    {
        var query = ParseOk("\"/file\"");

        Assert.Equal(TargetKindFilter.Any, query.Kind);
        Assert.Equal(["/file"], Terms(query));
    }

    [Fact]
    public void SettingCommand_OpensSettings()
    {
        var result = SlashCommandParser.Parse("/setting");

        Assert.Equal(ParseOutcome.OpenSettings, result.Outcome);
        Assert.Null(result.Query);
    }

    [Fact]
    public void SettingCommand_IsCaseInsensitive() =>
        Assert.Equal(ParseOutcome.OpenSettings, SlashCommandParser.Parse("  /Setting  ").Outcome);

    // ---- /all と /reveal ----

    [Theory]
    [InlineData("")]
    [InlineData("契約")]
    [InlineData("/file /missing メモ")]
    public void WithoutVisibilityCommand_HiddenIsExcluded(string input) =>
        Assert.Equal(VisibilityFilter.VisibleOnly, ParseOk(input).Visibility);

    [Fact]
    public void AllCommand_IgnoresHiddenRules() =>
        Assert.Equal(VisibilityFilter.All, ParseOk("/all").Visibility);

    [Fact]
    public void RevealCommand_SelectsHiddenOnly() =>
        Assert.Equal(VisibilityFilter.HiddenOnly, ParseOk("/reveal").Visibility);

    [Fact]
    public void VisibilityCommand_KeepsTheFollowingTerms()
    {
        var query = ParseOk("/reveal 契約 pdf");

        Assert.Equal(VisibilityFilter.HiddenOnly, query.Visibility);
        Assert.Equal(["契約", "pdf"], Terms(query));
    }

    [Theory]
    [InlineData("/ALL")]
    [InlineData("/All")]
    public void AllCommand_IsCaseInsensitive(string input) =>
        Assert.Equal(VisibilityFilter.All, ParseOk(input).Visibility);

    [Theory]
    [InlineData("/file /reveal メモ")]
    [InlineData("/reveal /file メモ")]
    public void RevealCommand_CombinesWithKindInAnyOrder(string input)
    {
        var query = ParseOk(input);

        Assert.Equal(TargetKindFilter.FileOnly, query.Kind);
        Assert.Equal(VisibilityFilter.HiddenOnly, query.Visibility);
        Assert.Equal(["メモ"], Terms(query));
    }

    /// <summary>存在状態とは独立した軸なので併用できる。</summary>
    [Theory]
    [InlineData("/reveal /missing")]
    [InlineData("/missing /reveal")]
    public void RevealCommand_CombinesWithMissing(string input)
    {
        var query = ParseOk(input);

        Assert.Equal(LinkStateFilter.MissingOnly, query.LinkState);
        Assert.Equal(VisibilityFilter.HiddenOnly, query.Visibility);
    }

    [Fact]
    public void AllCommand_CombinesWithMissing()
    {
        var query = ParseOk("/all /missing 契約");

        Assert.Equal(LinkStateFilter.MissingOnly, query.LinkState);
        Assert.Equal(VisibilityFilter.All, query.Visibility);
    }

    [Fact]
    public void VisibilityCommand_CombinesWithEveryFilterCommand()
    {
        var query = ParseOk("/reveal /missing /d 20260809 /type txt 予算");

        Assert.Equal(VisibilityFilter.HiddenOnly, query.Visibility);
        Assert.Equal(LinkStateFilter.MissingOnly, query.LinkState);
        Assert.Equal("txt", query.Extension);
        Assert.Equal(new DateOnly(2026, 8, 9), query.AccessedFrom);
        Assert.Equal(["予算"], Terms(query));
    }

    /// <summary>同じコマンドの重複は弾かない。</summary>
    [Theory]
    [InlineData("/all", "/all /all")]
    [InlineData("/reveal", "/reveal /reveal")]
    public void VisibilityCommand_DuplicateIsAcceptedAndIdempotent(string onceInput, string twiceInput)
    {
        // MissingCommand_DuplicateIsAcceptedAndIdempotent と同じ理由で条件ごとに突き合わせる。
        var once = ParseOk($"{onceInput} 契約");
        var twice = ParseOk($"{twiceInput} 契約");

        Assert.Equal(once.Visibility, twice.Visibility);
        Assert.Equal(once.LinkState, twice.LinkState);
        Assert.Equal(once.Kind, twice.Kind);
        Assert.Equal(Terms(once), Terms(twice));
    }

    /// <summary>片方がもう片方を打ち消すので構文エラーにする。</summary>
    [Theory]
    [InlineData("/all /reveal")]
    [InlineData("/reveal /all")]
    [InlineData("/all /reveal 契約")]
    [InlineData("/file /all /reveal メモ")]
    public void ConflictingVisibilityCommands_AreRejected(string input) =>
        Assert.Equal(ParseErrorKind.ConflictingVisibility, ParseError(input));

    [Fact]
    public void VisibilityCommand_InTheMiddleOfTermsIsATerm()
    {
        var query = ParseOk("メモ /all");

        Assert.Equal(VisibilityFilter.VisibleOnly, query.Visibility);
        Assert.Equal(["メモ", "/all"], Terms(query));
    }

    // ---- /app （アプリランチャーへの切り替え） ----

    [Fact]
    public void LauncherCommand_SwitchesToTheLauncher()
    {
        var result = SlashCommandParser.Parse("/app");

        Assert.Equal(ParseOutcome.OpenLauncher, result.Outcome);
        Assert.Null(result.Query);
    }

    [Theory]
    [InlineData("  /app  ")]
    [InlineData("/app")]
    [InlineData("/a")]
    public void LauncherCommand_IgnoresSurroundingWhitespace(string input) =>
        Assert.Equal(ParseOutcome.OpenLauncher, SlashCommandParser.Parse(input).Outcome);

    /// <summary>
    /// **`//` はアプリランチャーではなく Recent Files**。0.1.4 までは逆だった。
    /// </summary>
    [Theory]
    [InlineData("//")]
    [InlineData("  //  ")]
    public void DoubleSlash_NowMeansTheRecentList(string input) =>
        Assert.Equal(ParseOutcome.OpenRecent, SlashCommandParser.Parse(input).Outcome);

    /// <summary>単独でのみ有効。`/setting` と同じ扱い。</summary>
    [Theory]
    [InlineData("/app メモ")]
    [InlineData("/app /file")]
    [InlineData("/file /app")]
    public void LauncherCommand_RejectsAnyCompanion(string input) =>
        Assert.Equal(ParseErrorKind.TrailingArgument, ParseError(input));

    /// <summary>`///` は切り替えとして受けない。打ち間違いを黙って通さない。</summary>
    [Fact]
    public void ThreeSlashes_IsAnUnknownCommand() =>
        Assert.Equal(ParseErrorKind.UnknownCommand, ParseError("///"));

    /// <summary>先頭以外に現れた `//` は検索語。</summary>
    [Fact]
    public void LauncherCommand_InTheMiddleOfTermsIsATerm()
    {
        var query = ParseOk("メモ //");

        Assert.Equal(["メモ", "//"], Terms(query));
    }

    // ---- /missing ----

    [Theory]
    [InlineData("")]
    [InlineData("メモ")]
    [InlineData("/file メモ")]
    [InlineData("/d 20260809")]
    public void WithoutMissingCommand_MissingIsExcluded(string input) =>
        Assert.Equal(LinkStateFilter.ExcludeMissing, ParseOk(input).LinkState);

    [Fact]
    public void MissingCommand_SwitchesToMissingOnly()
    {
        var query = ParseOk("/missing");

        Assert.Equal(LinkStateFilter.MissingOnly, query.LinkState);
        Assert.Empty(query.Terms);
    }

    [Fact]
    public void MissingCommand_KeepsTheFollowingTerms()
    {
        var query = ParseOk("/missing 契約 pdf");

        Assert.Equal(LinkStateFilter.MissingOnly, query.LinkState);
        Assert.Equal(["契約", "pdf"], Terms(query));
    }

    [Fact]
    public void MissingCommand_IsCaseInsensitive() =>
        Assert.Equal(LinkStateFilter.MissingOnly, ParseOk("/Missing").LinkState);

    [Theory]
    [InlineData("/file /missing メモ")]
    [InlineData("/missing /file メモ")]
    public void MissingCommand_CombinesWithKindInAnyOrder(string input)
    {
        var query = ParseOk(input);

        Assert.Equal(LinkStateFilter.MissingOnly, query.LinkState);
        Assert.Equal(TargetKindFilter.FileOnly, query.Kind);
        Assert.Equal(["メモ"], Terms(query));
    }

    [Theory]
    [InlineData("/missing /d 20260809 /type txt 予算")]
    [InlineData("/d 20260809 /type txt /missing 予算")]
    public void MissingCommand_CombinesWithEveryFilterCommand(string input)
    {
        var query = ParseOk(input);

        Assert.Equal(LinkStateFilter.MissingOnly, query.LinkState);
        Assert.Equal("txt", query.Extension);
        Assert.Equal(new DateOnly(2026, 8, 9), query.AccessedFrom);
        Assert.Equal(["予算"], Terms(query));
    }

    [Fact]
    public void MissingCommand_DuplicateIsAcceptedAndIdempotent()
    {
        // 引数を取らないフラグなので重複しても意味が変わらない。
        // SearchQuery は record だが Terms が IReadOnlyList のため既定の等価比較は参照比較になる。
        // 値で見たいので条件ごとに突き合わせる。
        var once = ParseOk("/missing 契約");
        var twice = ParseOk("/missing /missing 契約");

        Assert.Equal(once.LinkState, twice.LinkState);
        Assert.Equal(once.Kind, twice.Kind);
        Assert.Equal(once.Extension, twice.Extension);
        Assert.Equal(once.AccessedFrom, twice.AccessedFrom);
        Assert.Equal(once.AccessedTo, twice.AccessedTo);
        Assert.Equal(Terms(once), Terms(twice));
    }

    [Fact]
    public void MissingCommand_InTheMiddleOfTermsIsATerm()
    {
        var query = ParseOk("メモ /missing");

        Assert.Equal(LinkStateFilter.ExcludeMissing, query.LinkState);
        Assert.Equal(["メモ", "/missing"], Terms(query));
    }

    // ---- ワイルドカードと除外 ----

    [Theory]
    [InlineData("memo", "%memo%")]
    [InlineData("memo*2026", "%memo%2026%")]
    [InlineData("memo?", "%memo_%")]
    [InlineData("*memo*", "%%memo%%")]
    public void Wildcards_AreTranslatedIntoLikePatterns(string input, string expected) =>
        Assert.Equal(expected, Assert.Single(ParseOk(input).Terms).Pattern);

    [Theory]
    [InlineData("100%", @"%100\%%")]
    [InlineData("a_b", @"%a\_b%")]
    [InlineData(@"back\slash", @"%back\\slash%")]
    public void LikeSpecialCharacters_AreEscapedBeforeWildcards(string input, string expected)
    {
        // エスケープしてから * ? を置き換える。順序が逆だと、置き換えて作った % を
        // 自分でエスケープしてワイルドカードが死ぬ。
        Assert.Equal(expected, Assert.Single(ParseOk(input).Terms).Pattern);
    }

    [Fact]
    public void LeadingHyphen_MarksTheTermAsExcluded()
    {
        var query = ParseOk("memo -bak");

        Assert.Equal(["memo", "bak"], Terms(query));
        Assert.Equal(["bak"], Excluded(query));
    }

    [Fact]
    public void HyphenAlone_IsAnOrdinaryTerm()
    {
        // 外す対象が無いので除外にしない。
        var query = ParseOk("-");

        Assert.Equal(["-"], Terms(query));
        Assert.Empty(Excluded(query));
    }

    [Fact]
    public void HyphenInsideATerm_IsNotAnExclusion()
    {
        var query = ParseOk("2026-08");

        Assert.Equal(["2026-08"], Terms(query));
        Assert.Empty(Excluded(query));
    }

    [Fact]
    public void QuotedTerm_KeepsHyphenAndWildcardsLiteral()
    {
        // 囲む＝書いたとおりに探す。`-` で始まるファイル名を検索する手段。
        // `*` は LIKE の特殊文字ではないため、置き換えなければそのまま 1 文字として当たる。
        var query = ParseOk("\"-readme\" \"a*b\"");

        Assert.Empty(Excluded(query));
        Assert.Equal([@"%-readme%", @"%a*b%"], query.Terms.Select(t => t.Pattern));
    }

    [Fact]
    public void ExclusionsOnly_AreAllowed()
    {
        var query = ParseOk("-tmp -bak");

        Assert.Equal(2, query.Terms.Count);
        Assert.All(query.Terms, t => Assert.True(t.IsExcluded));
    }

    // ---- 検索語の当て先 ----

    [Fact]
    public void TermTarget_DefaultsToNameAndPath()
    {
        // 要件「通常検索は、ファイル名と対象パスを対象とする」。
        Assert.Equal(TermTarget.NameAndPath, ParseOk("メモ").Target);
    }

    [Theory]
    [InlineData(true, TermTarget.NameAndPath)]
    [InlineData(false, TermTarget.NameOnly)]
    public void ApplyTermTarget_FollowsTheSetting(bool searchFullPath, TermTarget expected)
    {
        var applied = SlashCommandParser.ApplyTermTarget(ParseOk("メモ"), searchFullPath);

        Assert.Equal(expected, applied.Target);
    }

    [Fact]
    public void ApplyTermTarget_LeavesTheOtherConditionsAlone()
    {
        // 変えるのは当て先だけ。絞り込みには影響しない。
        var query = ParseOk("/file /d 20260809 /missing メモ");

        var applied = SlashCommandParser.ApplyTermTarget(query, searchFullPath: false);

        Assert.Equal(query.Kind, applied.Kind);
        Assert.Equal(query.Extension, applied.Extension);
        Assert.Equal(query.AccessedFrom, applied.AccessedFrom);
        Assert.Equal(query.AccessedTo, applied.AccessedTo);
        Assert.Equal(query.LinkState, applied.LinkState);
        Assert.Equal(Terms(query), Terms(applied));
    }

    // ---- 異常系 ----

    [Theory]
    [InlineData("/")]
    [InlineData("/nope")]
    [InlineData("/files")]
    public void UnknownCommand(string input) =>
        Assert.Equal(ParseErrorKind.UnknownCommand, ParseError(input));

    [Theory]
    [InlineData("/file /folder")]
    [InlineData("/folder /file")]
    [InlineData("/file /type txt")]
    [InlineData("/type txt /folder")]
    public void ConflictingKind(string input) =>
        Assert.Equal(ParseErrorKind.ConflictingKind, ParseError(input));

    [Fact]
    public void DuplicateDate() =>
        Assert.Equal(ParseErrorKind.DuplicateDate, ParseError("/d 20260801 /d 20260809"));

    [Theory]
    [InlineData("/type")]
    [InlineData("/d")]
    [InlineData("/file /d")]
    public void MissingArgument(string input) =>
        Assert.Equal(ParseErrorKind.MissingArgument, ParseError(input));

    [Theory]
    [InlineData("/d 2026089")]   // 7 桁
    [InlineData("/d 202608091")] // 9 桁
    [InlineData("/d 20260230")]  // 暦上存在しない
    [InlineData("/d abcdefgh")]
    [InlineData("/d 20260801_20260809")]
    public void InvalidDate(string input) =>
        Assert.Equal(ParseErrorKind.InvalidDate, ParseError(input));

    [Fact]
    public void InvalidDateRange() =>
        Assert.Equal(ParseErrorKind.InvalidDateRange, ParseError("/d 20260809-20260801"));

    [Theory]
    [InlineData("/type .txt")]     // 先頭がドット
    [InlineData("/type \"txt md\"")] // 空白を含む
    [InlineData("/type txt,md")]   // 複数指定
    [InlineData("/type \"\"")]     // 空
    public void InvalidExtension(string input) =>
        Assert.Equal(ParseErrorKind.InvalidExtension, ParseError(input));

    [Theory]
    [InlineData("\"unclosed")]
    [InlineData("memo \"unclosed")]
    public void UnclosedQuote(string input) =>
        Assert.Equal(ParseErrorKind.UnclosedQuote, ParseError(input));

    [Theory]
    [InlineData("/setting foo")]
    [InlineData("/file /setting")]
    [InlineData("/missing /setting")]
    public void TrailingArgument(string input) =>
        Assert.Equal(ParseErrorKind.TrailingArgument, ParseError(input));

    [Fact]
    public void ErrorPosition_PointsAtOffendingToken()
    {
        var result = SlashCommandParser.Parse("/file /folder");

        Assert.Equal(ParseErrorKind.ConflictingKind, result.Error);
        Assert.Equal(6, result.ErrorPosition);
    }

    // ---- 既定「ファイルのみ」の適用規則 ----

    [Theory]
    // 設定オフのときは何も変えない。
    [InlineData("", false, TargetKindFilter.Any)]
    [InlineData("/folder", false, TargetKindFilter.FolderOnly)]
    // 設定オンかつ /folder /type がないときだけ FileOnly にする。
    [InlineData("", true, TargetKindFilter.FileOnly)]
    [InlineData("memo", true, TargetKindFilter.FileOnly)]
    [InlineData("/file", true, TargetKindFilter.FileOnly)]
    [InlineData("/d 20260809", true, TargetKindFilter.FileOnly)]
    [InlineData("/folder", true, TargetKindFilter.FolderOnly)]
    // /type 指定時は Any のまま。
    [InlineData("/type txt", true, TargetKindFilter.Any)]
    [InlineData("/type txt", false, TargetKindFilter.Any)]
    public void ApplyFileOnlyDefault(string input, bool fileOnlyByDefault, TargetKindFilter expected)
    {
        var query = SlashCommandParser.ApplyFileOnlyDefault(ParseOk(input), fileOnlyByDefault);

        Assert.Equal(expected, query.Kind);
    }
}

/// <summary><c>/favorites</c> の解析（要件「お気に入り」）。</summary>
public sealed class FavoritesCommandTests
{
    [Fact]
    public void Favorites_SwitchesMode()
    {
        var result = SlashCommandParser.Parse("/favorites");

        Assert.Equal(ParseOutcome.OpenFavorites, result.Outcome);
    }

    [Fact]
    public void Favorites_IsCaseInsensitiveLikeOtherCommands()
    {
        Assert.Equal(ParseOutcome.OpenFavorites, SlashCommandParser.Parse("/FAVORITES").Outcome);
    }

    [Fact]
    public void Favorites_RejectsArguments()
    {
        // `//` と同じ扱い（要件）。重ねる意味のあるコマンドが 1 つも無い。
        var result = SlashCommandParser.Parse("/favorites 予算");

        Assert.Equal(ParseOutcome.Error, result.Outcome);
        Assert.Equal(ParseErrorKind.TrailingArgument, result.Error);
    }

    [Fact]
    public void Favorites_RejectsCombinationWithOtherCommands()
    {
        Assert.Equal(ParseOutcome.Error, SlashCommandParser.Parse("/favorites /file").Outcome);
    }
}

/// <summary><c>/recent</c> とモードの切り替え。</summary>
public sealed class RecentCommandTests
{
    [Fact]
    public void Recent_SwitchesMode()
    {
        Assert.Equal(ParseOutcome.OpenRecent, SlashCommandParser.Parse("/recent").Outcome);
    }

    [Fact]
    public void Recent_IsCaseInsensitiveLikeOtherCommands()
    {
        Assert.Equal(ParseOutcome.OpenRecent, SlashCommandParser.Parse("/Recent").Outcome);
    }

    [Fact]
    public void Recent_RejectsArguments()
    {
        // `//` と同じ扱い。切り替えたうえで検索語を打つ。
        var result = SlashCommandParser.Parse("/recent 予算");

        Assert.Equal(ParseOutcome.Error, result.Outcome);
        Assert.Equal(ParseErrorKind.TrailingArgument, result.Error);
    }

    [Fact]
    public void Recent_RejectsCombinationWithOtherCommands()
    {
        Assert.Equal(ParseOutcome.Error, SlashCommandParser.Parse("/recent /file").Outcome);
    }

    // ---- 絞り込み欄から呼ぶ入口----

    [Theory]
    [InlineData("/recent", ParseOutcome.OpenRecent)]
    [InlineData("//", ParseOutcome.OpenRecent)]
    [InlineData("/r", ParseOutcome.OpenRecent)]
    [InlineData("/app", ParseOutcome.OpenLauncher)]
    [InlineData("/a", ParseOutcome.OpenLauncher)]
    [InlineData("/favorites", ParseOutcome.OpenFavorites)]
    [InlineData("/f", ParseOutcome.OpenFavorites)]
    [InlineData("/RECENT", ParseOutcome.OpenRecent)]
    [InlineData("  /favorites  ", ParseOutcome.OpenFavorites)]
    public void TryParseModeCommand_MatchesTheThreeModeCommands(string input, ParseOutcome expected)
    {
        Assert.True(SlashCommandParser.TryParseModeCommand(input, out var outcome));
        Assert.Equal(expected, outcome);
    }

    [Theory]
    [InlineData("/file")]
    [InlineData("/setting")]
    [InlineData("///")]
    [InlineData("/recent 予算")]
    [InlineData("社内/recent資料")]
    [InlineData("recent")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParseModeCommand_LeavesEverythingElseAsAFilterWord(string? input)
    {
        // **当てるのは入力全体が一致したときだけ**。アプリ名・表示名は任意の
        // 文字列なので、前後に語が付いた形まで奪うと絞り込めなくなる。
        Assert.False(SlashCommandParser.TryParseModeCommand(input, out var outcome));
        Assert.Equal(ParseOutcome.Search, outcome);
    }
}

/// <summary>エイリアス。表の割り当てをそのまま突き合わせる。</summary>
public sealed class CommandAliasTests
{
    /// <summary>モードの 3 つ。<c>//</c> は Recent Files。</summary>
    [Theory]
    [InlineData("/recent", ParseOutcome.OpenRecent)]
    [InlineData("/r", ParseOutcome.OpenRecent)]
    [InlineData("//", ParseOutcome.OpenRecent)]
    [InlineData("/app", ParseOutcome.OpenLauncher)]
    [InlineData("/a", ParseOutcome.OpenLauncher)]
    [InlineData("/favorites", ParseOutcome.OpenFavorites)]
    [InlineData("/f", ParseOutcome.OpenFavorites)]
    [InlineData("/setting", ParseOutcome.OpenSettings)]
    [InlineData("/s", ParseOutcome.OpenSettings)]
    [InlineData("/settings", ParseOutcome.OpenSettings)]
    public void ModeAndSettingAliases_ResolveToTheSameOutcome(string input, ParseOutcome expected) =>
        Assert.Equal(expected, SlashCommandParser.Parse(input).Outcome);

    [Theory]
    [InlineData("/file", TargetKindFilter.FileOnly)]
    [InlineData("/fl", TargetKindFilter.FileOnly)]
    [InlineData("/fi", TargetKindFilter.FileOnly)]
    [InlineData("/folder", TargetKindFilter.FolderOnly)]
    [InlineData("/fd", TargetKindFilter.FolderOnly)]
    [InlineData("/dir", TargetKindFilter.FolderOnly)]
    public void KindAliases_ResolveToTheSameFilter(string input, TargetKindFilter expected)
    {
        var result = SlashCommandParser.Parse($"{input} メモ");

        Assert.True(result.IsSearch);
        Assert.Equal(expected, result.Query.Kind);
    }

    [Theory]
    [InlineData("/type")]
    [InlineData("/t")]
    [InlineData("/ext")]
    public void TypeAliases_ResolveToTheSameExtension(string input)
    {
        var result = SlashCommandParser.Parse($"{input} txt メモ");

        Assert.True(result.IsSearch);
        Assert.Equal("txt", result.Query.Extension);
    }

    [Theory]
    [InlineData("/date")]
    [InlineData("/d")]
    public void DateAliases_ResolveToTheSameRange(string input)
    {
        var result = SlashCommandParser.Parse($"{input} 20260805 メモ");

        Assert.True(result.IsSearch);
        Assert.Equal(new DateOnly(2026, 8, 5), result.Query.AccessedFrom);
    }

    [Theory]
    [InlineData("/missing")]
    [InlineData("/m")]
    public void MissingAliases_ResolveToTheSameFilter(string input)
    {
        var result = SlashCommandParser.Parse($"{input} メモ");

        Assert.True(result.IsSearch);
        Assert.Equal(LinkStateFilter.MissingOnly, result.Query.LinkState);
    }

    [Theory]
    [InlineData("/reveal")]
    [InlineData("/hidden")]
    public void RevealAliases_ResolveToTheSameFilter(string input)
    {
        var result = SlashCommandParser.Parse($"{input} メモ");

        Assert.True(result.IsSearch);
        Assert.Equal(VisibilityFilter.HiddenOnly, result.Query.Visibility);
    }

    /// <summary>
    /// エイリアスも大文字小文字を区別しない。**主名と同じ経路を通っているかの確認**。
    /// </summary>
    [Theory]
    [InlineData("/FD")]
    [InlineData("/Dir")]
    public void Aliases_AreCaseInsensitive(string input)
    {
        var result = SlashCommandParser.Parse($"{input} メモ");

        Assert.True(result.IsSearch);
        Assert.Equal(TargetKindFilter.FolderOnly, result.Query.Kind);
    }

    /// <summary>**表に無い短縮は未知のまま。**黙って近いものへ寄せない。</summary>
    [Theory]
    [InlineData("/re")]
    [InlineData("/fav")]
    [InlineData("/ap")]
    [InlineData("///")]
    public void UnlistedAbbreviations_StayUnknown(string input) =>
        Assert.Equal(ParseErrorKind.UnknownCommand, SlashCommandParser.Parse(input).Error);

    /// <summary>エイリアスも主名と同じ併用規則に従う。</summary>
    [Theory]
    [InlineData("/fl /fd")]
    [InlineData("/d 20260805 /d 20260806")]
    public void Aliases_ObeyTheSameCombinationRules(string input) =>
        Assert.Equal(ParseOutcome.Error, SlashCommandParser.Parse(input).Outcome);
}
