using Xunit;

namespace Spellbook.App.Tests;

/// <summary>
/// 一覧の行の読み上げ名のテスト。
/// </summary>
/// <remarks>
/// 並びは画面と同じにする。内部の型の文字列が混ざらないことも、完全一致で確かめる。
/// </remarks>
public sealed class RowAutomationNameTests
{
    [Theory]
    [InlineData("未起動", @"C:\Apps\a.exe")]
    [InlineData("起動 3 回", AppRow.NoPathText)]
    public void AppRow_ReadsInTheOnScreenOrder(string launchText, string locationText)
    {
        var row = new AppRow(Entry: null!, "メモ帳", launchText, locationText);

        Assert.Equal($"メモ帳、{launchText}、{locationText}", row.AutomationName);
    }

    [Fact]
    public void FavoriteRow_ReadsTagsBetweenTheNameAndThePath()
    {
        var row = new FavoriteRow(Entry: null!, "議事録", ["仕事", "共有"], @"C:\a\memo.txt", IsMissing: false);

        Assert.Equal(@"議事録、仕事、共有、C:\a\memo.txt", row.AutomationName);
    }

    [Fact]
    public void FavoriteRow_WithoutTagsLeavesNoEmptyPart() =>
        Assert.Equal(
            @"議事録、C:\a\memo.txt",
            FavoriteRow.AutomationNameOf("議事録", [], @"C:\a\memo.txt"));

    [Fact]
    public void HiddenRuleRow_ReadsInTheOnScreenOrder()
    {
        var row = new HiddenRuleRow(Rule: null!, "フォルダ配下", @"C:\a", "2026-08-14");

        Assert.Equal(@"フォルダ配下、C:\a、2026-08-14", row.AutomationName);
    }
}
