using Spellbook.Core.Text;
using Xunit;

namespace Spellbook.Core.Tests.Text;

/// <summary>パスの省略表示に対する単体テスト。</summary>
public sealed class PathEllipsizerTests
{
    [Theory]
    [InlineData(@"C:\Users\taro\Documents\会議\議事録.docx", @"C:\Users\taro\Documents\会議\")]
    [InlineData(@"C:\dir\file.txt", @"C:\dir\")]
    [InlineData(@"\\fileserver\keiri\2026\予算\見積.xlsx", @"\\fileserver\keiri\2026\予算\")]
    public void GetParentDirectory_DropsTargetNameAndKeepsTrailingSeparator(string path, string expected) =>
        Assert.Equal(expected, PathEllipsizer.GetParentDirectory(path));

    [Fact]
    public void Candidates_FollowDriveExample()
    {
        var candidates = PathEllipsizer.GetCandidates(@"C:\Users\taro\Documents\会議\議事録.docx");

        // 1 段ずつ落とす。段階を飛ばすと、幅が余っていても余分に短くなる。
        Assert.Equal(
            [
                @"C:\Users\taro\Documents\会議\",
                @"C:\ … \taro\Documents\会議\",
                @"C:\ … \Documents\会議\",
                @"C:\ … \会議\",
            ],
            candidates);
    }

    [Fact]
    public void Candidates_TreatUncRootAsOneUnit()
    {
        // \\server\share までがルート。省略対象にしない。
        // 親が 2 セグメントしかないため「ルート + … + 末尾 2 セグメント」は
        // 省略なしの候補と同じ内容になる。実際には何も省いていないので " … " は出さない。
        var candidates = PathEllipsizer.GetCandidates(@"\\fileserver\keiri\2026\予算\見積.xlsx");

        Assert.Equal(
            [
                @"\\fileserver\keiri\2026\予算\",
                @"\\fileserver\keiri\ … \予算\",
            ],
            candidates);
    }

    [Fact]
    public void Candidates_ShortPathHasNoEllipsis()
    {
        var candidates = PathEllipsizer.GetCandidates(@"C:\dir\file.txt");

        // ルートを落とす候補は作らない。`dir\` は出ない。
        Assert.Equal([@"C:\dir\"], candidates);
    }

    [Theory]
    [InlineData(@"C:\file.txt", @"C:\")]
    [InlineData(@"\\server\share\file.txt", @"\\server\share\")]
    public void RootOnlyParent_HasSingleCandidate(string path, string expected)
    {
        var candidates = PathEllipsizer.GetCandidates(path);

        Assert.Equal([expected], candidates);
    }

    [Fact]
    public void VeryLongPath_DropsOneSegmentAtATime()
    {
        // 深いパスでも段階を飛ばさない。飛ばすと、幅が余っているのに
        // 末尾 2 セグメントまで一気に落ちる。
        var path = @"C:\a\b\c\d\e\f\g\h\i\j\k\target.txt";

        var candidates = PathEllipsizer.GetCandidates(path);

        Assert.Equal(@"C:\a\b\c\d\e\f\g\h\i\j\k\", candidates[0]);

        // このパスはセグメントが 1 文字ずつなので、先頭 3 段を落としてやっと
        // ` … \`（4 文字）の元が取れる。2 段目までの候補は「短くならない」ため落ちている。
        Assert.Equal(@"C:\ … \d\e\f\g\h\i\j\k\", candidates[1]);
        Assert.Equal(@"C:\ … \e\f\g\h\i\j\k\", candidates[2]);

        // 最短の候補でもドライブ文字は残る。
        Assert.Equal(@"C:\ … \j\k\", candidates[^2]);
        Assert.Equal(@"C:\ … \k\", candidates[^1]);

        Assert.Equal(9, candidates.Count);
    }

    [Theory]
    [InlineData(@"C:\a\bb\ccc\dddd\eeeee\target.txt")]          // 短いセグメント
    [InlineData(@"C:\Users\taro\Documents\会議\議事録.docx")]
    [InlineData(@"\\fileserver\keiri\2026\予算\見積.xlsx")]
    [InlineData(@"C:\a\b\c\d\e\f\g\h\i\j\k\target.txt")]
    public void Candidates_AreStrictlyShorterEachStep(string path)
    {
        // 呼び出し側は「収まる最初の候補」を採る。長い順でないと最善の候補を選べない。
        // ` … \` は 4 文字あるので、短いセグメントを 1 つ落としただけでは短くならない。
        // そういう候補は落としてある。
        var candidates = PathEllipsizer.GetCandidates(path);

        for (var i = 1; i < candidates.Count; i++)
        {
            Assert.True(
                candidates[i].Length < candidates[i - 1].Length,
                $"{i} 番目が前より短くない: '{candidates[i - 1]}' → '{candidates[i]}'");
        }
    }

    [Fact]
    public void Ellipsize_PicksFirstCandidateThatFits()
    {
        var path = @"C:\a\b\c\d\e\f\g\h\i\j\k\target.txt";

        // 14 文字に収まる範囲でできるだけ多く残す。`C:\ … \i\j\k\` は 13 文字。
        Assert.Equal(@"C:\ … \i\j\k\", PathEllipsizer.Ellipsize(path, s => s.Length <= 14));
        Assert.Equal(@"C:\a\b\c\d\e\f\g\h\i\j\k\", PathEllipsizer.Ellipsize(path, _ => true));
    }

    [Fact]
    public void Ellipsize_FallsBackToShortestWhenNothingFits()
    {
        var path = @"C:\a\b\c\d\e\f\g\h\i\j\k\target.txt";

        // どの候補も収まらない場合でも、中央省略で文字を欠けさせず最短候補を返す。
        // 最短でもルートは残る。はみ出す分は表示側の TextTrimming が引き受ける。
        Assert.Equal(@"C:\ … \k\", PathEllipsizer.Ellipsize(path, _ => false));
    }

    [Theory]
    [InlineData(@"C:\Users\taro\Documents\会議\議事録.docx", @"C:\")]
    [InlineData(@"C:\dir\file.txt", @"C:\")]
    [InlineData(@"\\fileserver\keiri\2026\予算\見積.xlsx", @"\\fileserver\keiri\")]
    [InlineData(@"\\fileserver01.corp.example.co.jp\shared-documents\2026\予算\見積.xlsx",
        @"\\fileserver01.corp.example.co.jp\shared-documents\")]
    public void EveryCandidate_KeepsTheRoot(string path, string root)
    {
        // 要件「パスが長い場合でも親フォルダ名とルートを確認できる表示にする」
        // 「ドライブパスではドライブ文字を表示する」「ネットワークパスでは UNC ルートを表示する」。
        // どれだけ狭くてもルートが消えないことを保証する。
        foreach (var candidate in PathEllipsizer.GetCandidates(path))
        {
            Assert.StartsWith(root, candidate, StringComparison.Ordinal);
        }

        Assert.StartsWith(root, PathEllipsizer.Ellipsize(path, _ => false), StringComparison.Ordinal);
    }

    [Fact]
    public void RootlessPath_StillFallsBackToTheLastSegment()
    {
        // ルートが無いパスでは、見せるべきルートも無い。先頭に " … " を置いても意味がないので
        // 末尾セグメントだけの形を残す。
        var candidates = PathEllipsizer.GetCandidates(@"a\b\c\target.txt");

        Assert.Equal(@"c\", candidates[^1]);
    }

    [Fact]
    public void ForwardSlashesAreAccepted()
    {
        Assert.Equal(@"C:\Users\taro\", PathEllipsizer.GetParentDirectory("C:/Users/taro/memo.txt"));
    }
}
