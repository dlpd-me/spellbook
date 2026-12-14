using System.Globalization;
using System.Text;
using Spellbook.Core.Text;
using Spellbook.Core.Time;

namespace Spellbook.Core.Search;

/// <summary>
/// 入力文字列を <see cref="SearchQuery"/> または構文エラーへ変換する。
/// </summary>
/// <remarks>
/// 字句解析でトークン列にしてから、先頭のコマンド群だけを構文解析する。
/// コマンドは入力の先頭にのみ置ける。検索語の途中に現れた <c>/file</c> などは検索語として扱う。
/// </remarks>
public static class SlashCommandParser
{
    private const string FileCommand = "/file";
    private const string FolderCommand = "/folder";
    private const string TypeCommand = "/type";
    private const string DateCommand = "/date";
    private const string MissingCommand = "/missing";
    private const string AllCommand = "/all";
    private const string RevealCommand = "/reveal";
    private const string LauncherCommand = "/app";
    private const string FavoritesCommand = "/favorites";
    private const string RecentCommand = "/recent";
    private const string SettingCommand = "/setting";

    /// <summary>
    /// エイリアスから主名への対応。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **エイリアスの定義はここ 1 か所だけ。**解析も <see cref="TryParseModeCommand"/> も
    /// <see cref="Canonicalize"/> を通すので、増やすときはこの表へ足せば両方に効く。
    /// 2 か所に分けると、モードの切り替えだけエイリアスが効かないといった食い違いが出る。
    /// </para>
    /// <para>
    /// **主名は表に載せない。**載せると「主名も別名も同じ扱い」に見えてしまうが、
    /// 画面に出す一覧（<c>Messages.CommandList</c>）は主名だけを並べる。
    /// </para>
    /// <para>
    /// <c>//</c> は **Recent Files の別名**。0.1.4 まではアプリランチャーだった。
    /// </para>
    /// </remarks>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["/r"] = RecentCommand,
        ["//"] = RecentCommand,
        ["/a"] = LauncherCommand,
        ["/f"] = FavoritesCommand,
        ["/fl"] = FileCommand,
        ["/fi"] = FileCommand,
        ["/fd"] = FolderCommand,
        ["/dir"] = FolderCommand,
        ["/t"] = TypeCommand,
        ["/ext"] = TypeCommand,
        ["/d"] = DateCommand,
        ["/m"] = MissingCommand,
        ["/hidden"] = RevealCommand,
        ["/s"] = SettingCommand,
        ["/settings"] = SettingCommand,
    };

    /// <summary>
    /// エイリアスなら主名へ置き換える。主名と未知の語はそのまま返す。
    /// </summary>
    /// <param name="name">**小文字化済み**のコマンド名。</param>
    /// <remarks>
    /// 未知の語をそのまま返すのは、<c>///</c> のような打ち間違いを
    /// <c>UnknownCommand</c> のまま落とすため。ここで既定へ倒すと黙って通る。
    /// </remarks>
    private static string Canonicalize(string name) =>
        Aliases.TryGetValue(name, out var canonical) ? canonical : name;

    /// <summary>
    /// 入力全体がモードの切り替えコマンドなら、その切り替えを返す。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **アプリモードとお気に入りモードの絞り込み欄から呼ぶための入口。**あちらは
    /// <see cref="Parse"/> を通さず（コマンドを解釈しない）、この 3 つだけを例外にする。
    /// 既定モードがアプリやお気に入りのとき、他のモードへ入る手段がこれしか無い。
    /// </para>
    /// <para>
    /// **当てるのは前後の空白を除いた入力全体が一致したときだけ。**前後に語が付いていれば
    /// 絞り込みの語として扱う（<c>社内/recent資料</c> のような語を壊さない）。
    /// 当てる規則をここ 1 か所へ置き、モード側と食い違わせない。
    /// </para>
    /// </remarks>
    public static bool TryParseModeCommand(string? input, out ParseOutcome outcome)
    {
        // **エイリアスもここで効かせる**。`Parse` と同じ `Canonicalize` を通すので、
        // 表へ足したものが両方に効く。
        var name = Canonicalize(input?.Trim().ToLowerInvariant() ?? string.Empty);

        outcome = name switch
        {
            RecentCommand => ParseOutcome.OpenRecent,
            LauncherCommand => ParseOutcome.OpenLauncher,
            FavoritesCommand => ParseOutcome.OpenFavorites,
            _ => ParseOutcome.Search,
        };

        return outcome != ParseOutcome.Search;
    }

    public static ParseResult Parse(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return ParseResult.Search(SearchQuery.Empty);
        }

        if (!TryTokenize(input, out var tokens, out var unclosedQuotePosition))
        {
            return ParseResult.Failure(ParseErrorKind.UnclosedQuote, unclosedQuotePosition);
        }

        if (tokens.Count == 0)
        {
            return ParseResult.Search(SearchQuery.Empty);
        }

        var kind = TargetKindFilter.Any;
        var kindCommandSeen = false;
        string? extension = null;
        DateOnly? from = null;
        DateOnly? to = null;
        var dateCommandSeen = false;
        var linkState = LinkStateFilter.ExcludeMissing;
        var visibility = VisibilityFilter.VisibleOnly;

        var index = 0;
        while (index < tokens.Count)
        {
            var token = tokens[index];

            // 引用符付きは常に検索語。コマンドとしては解釈しない。
            if (token.IsQuoted || !token.Text.StartsWith('/'))
            {
                break;
            }

            var name = Canonicalize(token.Text.ToLowerInvariant());
            switch (name)
            {
                case FileCommand:
                case FolderCommand:
                    if (kindCommandSeen)
                    {
                        return ParseResult.Failure(ParseErrorKind.ConflictingKind, token.Position);
                    }

                    kind = name == FileCommand ? TargetKindFilter.FileOnly : TargetKindFilter.FolderOnly;
                    kindCommandSeen = true;
                    index++;
                    break;

                case TypeCommand:
                {
                    if (kindCommandSeen)
                    {
                        return ParseResult.Failure(ParseErrorKind.ConflictingKind, token.Position);
                    }

                    if (index + 1 >= tokens.Count)
                    {
                        return ParseResult.Failure(ParseErrorKind.MissingArgument, token.Position);
                    }

                    var argument = tokens[index + 1];
                    if (!TryParseExtension(argument.Text, out var parsedExtension))
                    {
                        return ParseResult.Failure(ParseErrorKind.InvalidExtension, argument.Position);
                    }

                    // /type は拡張子で自然にファイルへ絞られるため Kind は Any のままにする。
                    extension = parsedExtension;
                    kindCommandSeen = true;
                    index += 2;
                    break;
                }

                case DateCommand:
                {
                    if (dateCommandSeen)
                    {
                        return ParseResult.Failure(ParseErrorKind.DuplicateDate, token.Position);
                    }

                    if (index + 1 >= tokens.Count)
                    {
                        return ParseResult.Failure(ParseErrorKind.MissingArgument, token.Position);
                    }

                    var argument = tokens[index + 1];
                    var dateError = ParseDateSpec(argument.Text, out from, out to);
                    if (dateError != ParseErrorKind.None)
                    {
                        return ParseResult.Failure(dateError, argument.Position);
                    }

                    dateCommandSeen = true;
                    index += 2;
                    break;
                }

                case MissingCommand:
                    // 引数を取らないフラグ。2 つ以上書かれても意味が変わらないので、
                    // 重複を構文エラーにしない。
                    linkState = LinkStateFilter.MissingOnly;
                    index++;
                    break;

                case AllCommand:
                case RevealCommand:
                {
                    var requested = name == AllCommand
                        ? VisibilityFilter.All
                        : VisibilityFilter.HiddenOnly;

                    // 片方がもう片方を打ち消す組み合わせだけを弾く。
                    // 同じコマンドの重複は /missing に合わせて許す。
                    if (visibility != VisibilityFilter.VisibleOnly && visibility != requested)
                    {
                        return ParseResult.Failure(ParseErrorKind.ConflictingVisibility, token.Position);
                    }

                    visibility = requested;
                    index++;
                    break;
                }

                case LauncherCommand:
                    // /app は情報源の切り替え。/setting と同じく単独でのみ有効。
                    // 併用を認めないのは、アプリ一覧に種別・拡張子・日付・存在状態・非表示の
                    // どれも無く、重ねる意味のあるコマンドが 1 つも無いため。
                    //
                    // **`//` はここへ来ない**。0.1.4 まではアプリランチャーだったが、
                    // Recent Files の別名へ移した。`Canonicalize` が `/recent` に写す。
                    if (tokens.Count > 1)
                    {
                        var position = index + 1 < tokens.Count ? tokens[index + 1].Position : token.Position;
                        return ParseResult.Failure(ParseErrorKind.TrailingArgument, position);
                    }

                    return ParseResult.OpenLauncher();

                case FavoritesCommand:
                    // `//` と同じ扱い（要件）。お気に入りにも種別・拡張子・日付・存在状態・
                    // 非表示のどれも無く、重ねる意味のあるコマンドが 1 つも無い。
                    if (tokens.Count > 1)
                    {
                        var position = index + 1 < tokens.Count ? tokens[index + 1].Position : token.Position;
                        return ParseResult.Failure(ParseErrorKind.TrailingArgument, position);
                    }

                    return ParseResult.OpenFavorites();

                case RecentCommand:
                    // `//` と同じ扱い。Recent Files への「行き先」で、
                    // 絞り込みではない。切り替えたうえで検索語を打つ。
                    if (tokens.Count > 1)
                    {
                        var position = index + 1 < tokens.Count ? tokens[index + 1].Position : token.Position;
                        return ParseResult.Failure(ParseErrorKind.TrailingArgument, position);
                    }

                    return ParseResult.OpenRecent();

                case SettingCommand:
                    // /setting は単独でのみ有効。後続の語も他コマンドとの併用も認めない。
                    if (tokens.Count > 1)
                    {
                        var position = index + 1 < tokens.Count ? tokens[index + 1].Position : token.Position;
                        return ParseResult.Failure(ParseErrorKind.TrailingArgument, position);
                    }

                    return ParseResult.OpenSettings();

                default:
                    return ParseResult.Failure(ParseErrorKind.UnknownCommand, token.Position);
            }
        }

        var terms = new List<SearchTerm>();
        for (; index < tokens.Count; index++)
        {
            if (BuildTerm(tokens[index]) is { } term)
            {
                terms.Add(term);
            }
        }

        return ParseResult.Search(
            new SearchQuery(
                kind,
                extension,
                from,
                to,
                terms,
                linkState,
                Visibility: visibility));
    }

    /// <summary>
    /// 設定「既定でファイルのみを表示・検索する」を適用する。
    /// </summary>
    /// <remarks>
    /// <c>/folder</c> と <c>/type</c> のいずれもない場合にだけ <see cref="TargetKindFilter.FileOnly"/> にする。
    /// <c>/type</c> 指定時に <c>Kind</c> を強制しない。
    /// 検索語未入力の初期表示にも適用する。
    /// </remarks>
    public static SearchQuery ApplyFileOnlyDefault(SearchQuery query, bool fileOnlyByDefault)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (!fileOnlyByDefault || query.Kind != TargetKindFilter.Any || query.Extension is not null)
        {
            return query;
        }

        return query with { Kind = TargetKindFilter.FileOnly };
    }

    /// <summary>
    /// 設定「ファイル名だけではなくフルパスも検索対象にする」を適用する。
    /// </summary>
    /// <param name="query">解析済みの条件。</param>
    /// <param name="searchFullPath">パスも対象にするか。既定はする。</param>
    /// <remarks>
    /// 変えるのは**検索語の当て先だけ**。種別・拡張子・日付・存在状態の絞り込みには影響しない。
    /// </remarks>
    public static SearchQuery ApplyTermTarget(SearchQuery query, bool searchFullPath)
    {
        ArgumentNullException.ThrowIfNull(query);

        return searchFullPath
            ? query with { Target = TermTarget.NameAndPath }
            : query with { Target = TermTarget.NameOnly };
    }

    /// <summary>
    /// トークン 1 つを検索語へ変換する。
    /// </summary>
    /// <returns>空白だけの語なら <c>null</c>。</returns>
    /// <remarks>
    /// <para>
    /// **引用符で囲んだ語は書いたとおりに探す**。先頭の <c>-</c> は除外の印にならず、
    /// <c>*</c> <c>?</c> もそのままの文字になる。`-` で始まるファイル名を検索する手段。
    /// </para>
    /// <para>
    /// <c>-</c> 1 文字だけの語は除外にしない。外す対象が無いため、検索語として扱う。
    /// </para>
    /// </remarks>
    private static SearchTerm? BuildTerm(Token token)
    {
        var text = token.Text;
        var excluded = false;

        if (!token.IsQuoted && text.Length > 1 && text[0] == '-')
        {
            excluded = true;
            text = text[1..];
        }

        var normalized = TextNormalizer.Normalize(text);
        if (normalized.Length == 0)
        {
            return null;
        }

        return new SearchTerm(
            TextNormalizer.ToSearchPattern(normalized, expandWildcards: !token.IsQuoted),
            excluded);
    }

    private readonly record struct Token(string Text, int Position, bool IsQuoted);

    /// <summary>
    /// 字句解析。空白区切りの語と、<c>"</c> で囲んだ語に分ける。
    /// 囲みの中の <c>""</c> は <c>"</c> 1 文字を表す。
    /// </summary>
    private static bool TryTokenize(string input, out List<Token> tokens, out int unclosedQuotePosition)
    {
        tokens = [];
        unclosedQuotePosition = 0;

        var i = 0;
        while (i < input.Length)
        {
            if (input[i] is ' ' or '\t')
            {
                i++;
                continue;
            }

            var start = i;

            if (input[i] == '"')
            {
                i++;
                var builder = new StringBuilder();
                var closed = false;
                while (i < input.Length)
                {
                    if (input[i] == '"')
                    {
                        if (i + 1 < input.Length && input[i + 1] == '"')
                        {
                            builder.Append('"');
                            i += 2;
                            continue;
                        }

                        i++;
                        closed = true;
                        break;
                    }

                    builder.Append(input[i]);
                    i++;
                }

                if (!closed)
                {
                    unclosedQuotePosition = start;
                    return false;
                }

                tokens.Add(new Token(builder.ToString(), start, IsQuoted: true));
                continue;
            }

            while (i < input.Length && input[i] is not (' ' or '\t'))
            {
                i++;
            }

            tokens.Add(new Token(input[start..i], start, IsQuoted: false));
        }

        return true;
    }

    /// <summary>拡張子の検証。小文字・ドットなし・英数字とアンダースコアとハイフンのみ。</summary>
    private static bool TryParseExtension(string value, out string extension)
    {
        extension = string.Empty;
        if (value.Length == 0 || value[0] == '.')
        {
            return false;
        }

        foreach (var c in value)
        {
            var allowed = char.IsAsciiLetterOrDigit(c) || c is '_' or '-';
            if (!allowed)
            {
                return false;
            }
        }

        extension = value.ToLowerInvariant();
        return true;
    }

    /// <summary><c>date_spec</c>（<c>YYYYMMDD</c> または <c>YYYYMMDD-YYYYMMDD</c>）を解析する。</summary>
    private static ParseErrorKind ParseDateSpec(string value, out DateOnly? from, out DateOnly? to)
    {
        from = null;
        to = null;

        if (value.Length == 8)
        {
            if (!TryParseDate(value, out var single))
            {
                return ParseErrorKind.InvalidDate;
            }

            from = single;
            to = single;
            return ParseErrorKind.None;
        }

        if (value.Length == 17 && value[8] == '-')
        {
            if (!TryParseDate(value[..8], out var start) || !TryParseDate(value[9..], out var end))
            {
                return ParseErrorKind.InvalidDate;
            }

            if (start > end)
            {
                return ParseErrorKind.InvalidDateRange;
            }

            from = start;
            to = end;
            return ParseErrorKind.None;
        }

        return ParseErrorKind.InvalidDate;
    }

    private static bool TryParseDate(string value, out DateOnly date)
    {
        date = default;

        foreach (var c in value)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        var dateKey = int.Parse(value, CultureInfo.InvariantCulture);
        if (!Timestamps.TryFromDateKey(dateKey, out var parsed))
        {
            return false;
        }

        date = parsed.Value;
        return true;
    }
}
