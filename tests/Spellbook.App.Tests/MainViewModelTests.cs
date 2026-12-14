using System.Collections.Specialized;
using System.Diagnostics;
using Spellbook.App.ViewModels;
using Spellbook.Core.Domain;
using Spellbook.Core.Search;
using Spellbook.Platform.Windows.Shell;
using Spellbook.Tests.Shared;
using Xunit;

namespace Spellbook.App.Tests;

/// <summary>ViewModel の状態遷移テスト。</summary>
public sealed class MainViewModelTests
{
    private sealed class StubProbe(ExistenceResult result) : ITargetExistenceProbe
    {
        public int CallCount { get; private set; }

        public ExistenceResult Check(string targetPath, TargetKind kind)
        {
            CallCount++;
            return result;
        }
    }

    private sealed class StubStarter : IProcessStarter
    {
        public Exception? ThrowOnStart { get; set; }

        public int StartCount { get; private set; }

        public void Start(ProcessStartInfo startInfo)
        {
            StartCount++;
            if (ThrowOnStart is not null)
            {
                throw ThrowOnStart;
            }
        }
    }

    private static MainViewModel Create(
        FakeRepository repository,
        ExistenceResult existence = ExistenceResult.Exists,
        StubStarter? starter = null,
        ManualTimeProvider? time = null) =>
        new(repository,
            new ShellLauncher(new StubProbe(existence), starter ?? new StubStarter()),
            time ?? new ManualTimeProvider());

    /// <summary>デバウンスを経過させ、続く検索の完了を待つ。</summary>
    /// <remarks>
    /// **実時間の待ちで合否を決めない。** 以前は「デバウンス + 1 秒」待っていたが、
    /// テストプロジェクトの並行実行で CPU を奪われると、デバウンス後の検索が間に合わずに
    /// 落ちる先がテストごとに変わっていた。
    /// 経過は注入した時計で作り、完了はタスクで待ち合わせる。待ち時間には依存しない。
    /// </remarks>
    private static async Task SettleAsync(MainViewModel viewModel, ManualTimeProvider time)
    {
        time.Advance(MainViewModel.DebounceInterval);
        await viewModel.PendingWorkForTesting;
    }

    // ---- 初期表示 ----

    [Fact]
    public void InitialState_IsInitialWithoutStatus()
    {
        var viewModel = Create(new FakeRepository());

        Assert.Equal(MainViewStatus.Initial, viewModel.Status);
        Assert.Null(viewModel.StatusMessage);
        Assert.Null(viewModel.Hint);
        Assert.Empty(viewModel.Results);
        Assert.False(viewModel.CanOpenSelected);
    }

    [Fact]
    public async Task EmptyInput_LoadsTheMostRecentEntries()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt", @"C:\a\3.txt");
        var viewModel = Create(repository);

        await viewModel.SearchAsync();

        Assert.Equal(MainViewStatus.Results, viewModel.Status);
        Assert.Equal(3, viewModel.Results.Count);
        Assert.Equal(0, viewModel.SelectedIndex);
        Assert.Null(viewModel.StatusMessage);
    }

    // ---- 0 件----

    [Fact]
    public async Task NoResults_ShowsTheEmptyMessage()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var time = new ManualTimeProvider();
        var viewModel = Create(repository, time: time);

        viewModel.OnSearchTextChanged("見つからない語");
        await SettleAsync(viewModel, time);

        Assert.Equal(MainViewStatus.Empty, viewModel.Status);
        Assert.Equal(Messages.NoResults, viewModel.StatusMessage);
        Assert.Empty(viewModel.Results);
        Assert.Equal(-1, viewModel.SelectedIndex);

        // 0 件のときは Enter 系を無効にする。
        Assert.False(viewModel.CanOpenSelected);
    }

    // ---- 構文エラー----

    [Fact]
    public async Task SyntaxError_KeepsPreviousResultsAndShowsHint()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");
        var time = new ManualTimeProvider();
        var viewModel = Create(repository, time: time);

        await viewModel.SearchAsync();
        Assert.Equal(2, viewModel.Results.Count);

        viewModel.OnSearchTextChanged("/file /folder");
        await SettleAsync(viewModel, time);

        Assert.Equal(MainViewStatus.SyntaxError, viewModel.Status);
        Assert.Equal(Messages.SyntaxHint(ParseErrorKind.ConflictingKind), viewModel.Hint);

        // 直前の結果を表示したままにする。
        Assert.Equal(2, viewModel.Results.Count);
    }

    [Fact]
    public async Task SyntaxError_DoesNotRunAQuery()
    {
        var repository = new FakeRepository();
        var time = new ManualTimeProvider();
        var viewModel = Create(repository, time: time);

        viewModel.OnSearchTextChanged("/d 20260230");
        await SettleAsync(viewModel, time);

        Assert.Empty(repository.Queries);
    }

    [Fact]
    public async Task RecoveringFromSyntaxError_ClearsTheHint()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\memo.txt");
        var time = new ManualTimeProvider();
        var viewModel = Create(repository, time: time);

        viewModel.OnSearchTextChanged("/file /folder");
        await SettleAsync(viewModel, time);
        Assert.NotNull(viewModel.Hint);

        viewModel.OnSearchTextChanged("memo");
        await SettleAsync(viewModel, time);

        Assert.Null(viewModel.Hint);
        Assert.Equal(MainViewStatus.Results, viewModel.Status);
    }

    // ---- デバウンスと取り消し----

    [Fact]
    public async Task ImeComposition_DoesNotTriggerASearch()
    {
        // IME 変換中は検索しない。
        var repository = new FakeRepository();
        var time = new ManualTimeProvider();
        var viewModel = Create(repository, time: time);

        viewModel.OnSearchTextChanged("かいぎ", isImeComposing: true);
        await SettleAsync(viewModel, time);

        Assert.Empty(repository.Queries);
        Assert.Equal("かいぎ", viewModel.SearchText);
    }

    [Fact]
    public async Task ImeComposition_SearchesOnceCommitted()
    {
        var repository = new FakeRepository();
        var time = new ManualTimeProvider();
        var viewModel = Create(repository, time: time);

        viewModel.OnSearchTextChanged("かいぎ", isImeComposing: true);
        viewModel.OnSearchTextChanged("会議", isImeComposing: false);
        await SettleAsync(viewModel, time);

        Assert.Single(repository.Queries);
    }

    [Fact]
    public async Task ImeComposition_CancelsTheDebounceThatWasAlreadyPending()
    {
        // 変換の直前に打った文字のデバウンスが、変換中に満期を迎えてはいけない。
        // 変換中に検索が走ると一覧が更新され、その更新が変換を確定させる（利用者からの報告）。
        var repository = new FakeRepository();
        var time = new ManualTimeProvider();
        var viewModel = Create(repository, time: time);

        viewModel.OnSearchTextChanged("k", isImeComposing: false);          // デバウンスが張られる
        viewModel.OnSearchTextChanged("かいぎ", isImeComposing: true);      // 変換が始まる
        time.Advance(MainViewModel.DebounceInterval);                        // 満期
        await viewModel.PendingWorkForTesting;

        Assert.Empty(repository.Queries);

        // 確定したら、確定後の文字列で 1 回だけ走る。
        viewModel.OnSearchTextChanged("会議", isImeComposing: false);
        await SettleAsync(viewModel, time);

        var query = Assert.Single(repository.Queries);
        Assert.Equal(["%会議%"], query.Terms.Select(t => t.Pattern));
    }

    [Fact]
    public async Task RapidTyping_IsDebouncedIntoOneQuery()
    {
        var repository = new FakeRepository();
        var time = new ManualTimeProvider();
        var viewModel = Create(repository, time: time);

        foreach (var text in new[] { "a", "ab", "abc", "abcd" })
        {
            viewModel.OnSearchTextChanged(text);

            // デバウンス（150 ms）より短い間隔で打つ。手で進めるので負荷に左右されない。
            time.Advance(TimeSpan.FromMilliseconds(20));
        }

        await SettleAsync(viewModel, time);

        Assert.Single(repository.Queries);
        Assert.Equal(["%abcd%"], repository.Queries[0].Terms.Select(t => t.Pattern));
    }

    [Fact]
    public void DebounceInterval_Is150Milliseconds() =>
        Assert.Equal(TimeSpan.FromMilliseconds(150), MainViewModel.DebounceInterval);

    // ---- 既定「ファイルのみ」----

    [Fact]
    public async Task FilesOnlyByDefault_IsAppliedToTheQuery()
    {
        var repository = new FakeRepository();
        var viewModel = Create(repository);
        viewModel.FilesOnlyByDefault = true;

        await viewModel.SearchAsync();

        Assert.Equal(TargetKindFilter.FileOnly, repository.Queries[0].Kind);
    }

    [Fact]
    public async Task FilesOnlyByDefault_IsNotAppliedWhenFolderIsRequested()
    {
        var repository = new FakeRepository();
        var time = new ManualTimeProvider();
        var viewModel = Create(repository, time: time);
        viewModel.FilesOnlyByDefault = true;

        viewModel.OnSearchTextChanged("/folder");
        await SettleAsync(viewModel, time);

        Assert.Equal(TargetKindFilter.FolderOnly, repository.Queries[0].Kind);
    }

    // ---- ページング----

    [Fact]
    public async Task FirstPage_TakesTenItems()
    {
        var repository = new FakeRepository();
        repository.Seed([.. Enumerable.Range(0, 40).Select(i => $@"C:\a\{i:D3}.txt")]);
        var viewModel = Create(repository);

        await viewModel.SearchAsync();

        Assert.Equal(MainViewModel.FirstPageSize, viewModel.Results.Count);
        Assert.True(viewModel.HasMore);
    }

    [Fact]
    public async Task LoadMore_AppendsTwentyItems()
    {
        var repository = new FakeRepository();
        repository.Seed([.. Enumerable.Range(0, 40).Select(i => $@"C:\a\{i:D3}.txt")]);
        var viewModel = Create(repository);

        await viewModel.SearchAsync();
        await viewModel.LoadMoreAsync();

        Assert.Equal(MainViewModel.FirstPageSize + MainViewModel.NextPageSize, viewModel.Results.Count);
        Assert.Equal(
            viewModel.Results.Select(r => r.TargetPath).Distinct().Count(),
            viewModel.Results.Count);
    }

    [Fact]
    public async Task LoadMore_StopsAtTheEnd()
    {
        var repository = new FakeRepository();
        repository.Seed([.. Enumerable.Range(0, 15).Select(i => $@"C:\a\{i:D3}.txt")]);
        var viewModel = Create(repository);

        await viewModel.SearchAsync();
        await viewModel.LoadMoreAsync();
        await viewModel.LoadMoreAsync();

        Assert.Equal(15, viewModel.Results.Count);
        Assert.False(viewModel.HasMore);
    }

    [Fact]
    public async Task NewSearch_DiscardsPagingState()
    {
        // 検索語の変更時はページング状態を破棄して先頭から読み直す。
        var repository = new FakeRepository();
        repository.Seed([.. Enumerable.Range(0, 40).Select(i => $@"C:\a\{i:D3}.txt")]);
        var time = new ManualTimeProvider();
        var viewModel = Create(repository, time: time);

        await viewModel.SearchAsync();
        await viewModel.LoadMoreAsync();
        Assert.Equal(30, viewModel.Results.Count);

        viewModel.OnSearchTextChanged("00");
        await SettleAsync(viewModel, time);

        Assert.True(viewModel.Results.Count <= MainViewModel.FirstPageSize);
    }

    [Fact]
    public async Task LoadMore_IgnoresOverlappingRequests()
    {
        // スクロール中は要求が連続して届く。同じページを二重に積まないこと。
        var time = new ManualTimeProvider();
        var repository = new FakeRepository(time);
        repository.Seed([.. Enumerable.Range(0, 40).Select(i => $@"C:\a\{i:D3}.txt")]);
        var viewModel = Create(repository, time: time);

        await viewModel.SearchAsync();

        // 1 本目を返さないまま 2 本目を投げる。待ちは手で進める時計なので、
        // 負荷の高低で「1 本目が先に返ってしまう」ことが起きない。
        repository.SearchDelay = TimeSpan.FromMilliseconds(200);
        var first = viewModel.LoadMoreAsync();
        var second = viewModel.LoadMoreAsync();

        time.Advance(repository.SearchDelay);
        await Task.WhenAll(first, second);

        Assert.Equal(MainViewModel.FirstPageSize + MainViewModel.NextPageSize, viewModel.Results.Count);
        Assert.Equal(
            viewModel.Results.Select(r => r.TargetPath).Distinct().Count(),
            viewModel.Results.Count);
    }

    [Fact]
    public async Task LoadMore_DiscardsThePageWhenTheSearchReplacesResults()
    {
        // 読み込みを待つ間に検索が走ったら、古いページを末尾へ足さない。
        var time = new ManualTimeProvider();
        var repository = new FakeRepository(time);
        repository.Seed([.. Enumerable.Range(0, 40).Select(i => $@"C:\a\{i:D3}.txt")]);
        var viewModel = Create(repository, time: time);

        await viewModel.SearchAsync();

        repository.SearchDelay = TimeSpan.FromMilliseconds(800);
        var pending = viewModel.LoadMoreAsync();

        // 実行中の追加読み込みには影響しない。待ち時間はすでに始まっている。
        repository.SearchDelay = TimeSpan.Zero;
        viewModel.OnSearchTextChanged("00");

        // 検索を先に完了させてから、追加読み込みを返す。時計を進める順で順序を決めるので、
        // どちらが先に返るかが負荷で入れ替わらない。
        await SettleAsync(viewModel, time);
        time.Advance(TimeSpan.FromMilliseconds(800));
        await pending;

        Assert.All(viewModel.Results, r => Assert.Contains("00", r.TargetPath, StringComparison.Ordinal));
        Assert.True(viewModel.Results.Count <= MainViewModel.FirstPageSize);
    }

    // ---- 一覧の差分更新----

    /// <summary>一覧の変更通知を記録する。</summary>
    private static List<NotifyCollectionChangedEventArgs> RecordChanges(MainViewModel viewModel)
    {
        var changes = new List<NotifyCollectionChangedEventArgs>();
        viewModel.Results.CollectionChanged += (_, e) => changes.Add(e);
        return changes;
    }

    /// <summary>
    /// 検索語を変えて検索する。デバウンスの経過は待たない。
    /// </summary>
    /// <remarks>
    /// ここで確かめたいのは <c>Merge</c> の挙動であってデバウンスではない。
    /// タイマー待ちを挟むと負荷次第で取りこぼす（デバウンス自体は別のテストで見ている）。
    /// </remarks>
    private static Task SearchNowAsync(MainViewModel viewModel, string text)
    {
        viewModel.OnSearchTextChanged(text);
        return viewModel.SearchAsync();
    }

    [Fact]
    public async Task Research_DoesNotResetTheList()
    {
        // Reset が飛ぶと ListView がコンテナを全て作り直し、一覧が明滅する。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt", @"C:\a\3.txt");
        var viewModel = Create(repository);

        await viewModel.SearchAsync();
        var changes = RecordChanges(viewModel);

        await SearchNowAsync(viewModel, "1");

        Assert.DoesNotContain(changes, c => c.Action == NotifyCollectionChangedAction.Reset);
    }

    [Fact]
    public async Task SameResults_RaiseNoChangeAtAll()
    {
        // 表示のたびの再検索や、結果が変わらない打鍵で一覧を触らない。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt", @"C:\a\3.txt");
        var viewModel = Create(repository);

        await viewModel.SearchAsync();
        var changes = RecordChanges(viewModel);

        await viewModel.SearchAsync();

        Assert.Empty(changes);
        Assert.Equal(3, viewModel.Results.Count);
    }

    [Fact]
    public async Task NarrowedSearch_OnlyTouchesTheRowsThatDiffer()
    {
        // 先頭が据え置きになる絞り込み。1 行目はそのまま、2 行目が差し替わり、3 行目が消える。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\match1.txt", @"C:\a\other.txt", @"C:\a\match2.txt");
        var viewModel = Create(repository);

        await viewModel.SearchAsync();
        var first = viewModel.Results[0];
        var changes = RecordChanges(viewModel);

        await SearchNowAsync(viewModel, "match");

        Assert.Equal(2, viewModel.Results.Count);

        // 先頭は同じインスタンスのまま。通知も出ていない。
        Assert.Same(first, viewModel.Results[0]);
        Assert.DoesNotContain(changes, c => c.NewStartingIndex == 0 || c.OldStartingIndex == 0);

        Assert.Contains(changes, c => c.Action == NotifyCollectionChangedAction.Replace);
        Assert.Contains(changes, c => c.Action == NotifyCollectionChangedAction.Remove);
    }

    [Fact]
    public async Task WidenedSearch_AppendsTheNewRows()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\match1.txt", @"C:\a\match2.txt", @"C:\a\other.txt");
        var viewModel = Create(repository);

        await SearchNowAsync(viewModel, "match");
        Assert.Equal(2, viewModel.Results.Count);

        var changes = RecordChanges(viewModel);

        await SearchNowAsync(viewModel, string.Empty);

        Assert.Equal(3, viewModel.Results.Count);

        // 既存の 2 行はそのまま。3 行目が足されるだけ。
        Assert.All(changes, c => Assert.Equal(NotifyCollectionChangedAction.Add, c.Action));
        Assert.Single(changes);
    }

    [Fact]
    public async Task Research_NotifiesSelectionEvenWhenTheIndexIsUnchanged()
    {
        // 差分更新では選択行の差し替えで表示側の選択だけが外れる。
        // 添字が 0 のままでも通知を出し、表示を合わせ直させる。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");
        var viewModel = Create(repository);

        await viewModel.SearchAsync();
        Assert.Equal(0, viewModel.SelectedIndex);

        var notified = 0;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.SelectedIndex))
            {
                notified++;
            }
        };

        await SearchNowAsync(viewModel, "2");

        Assert.Equal(0, viewModel.SelectedIndex);
        Assert.True(notified > 0);
    }

    [Fact]
    public async Task ResultsUpdated_TellsReplacementFromLoadMore()
    {
        var repository = new FakeRepository();
        repository.Seed([.. Enumerable.Range(0, 40).Select(i => $@"C:\a\{i:D3}.txt")]);
        var viewModel = Create(repository);

        var updates = new List<bool>();
        viewModel.ResultsUpdated += replaced => updates.Add(replaced);

        await viewModel.SearchAsync();

        // 追加読み込みは入れ替えではない。入れ替え扱いにするとスクロールが先頭へ引き戻される。
        await viewModel.LoadMoreAsync();

        Assert.Equal([true, false], updates);
    }

    [Fact]
    public async Task ResultsUpdated_ClosesEveryUpdateThatWasOpened()
    {
        // 表示側は Updating で描き直しを止め、Updated で再開する。
        // 閉じ忘れると一覧が更新されなくなる。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");
        var viewModel = Create(repository);

        var depth = 0;
        var maxDepth = 0;
        viewModel.ResultsUpdating += () => maxDepth = Math.Max(maxDepth, ++depth);
        viewModel.ResultsUpdated += _ => depth--;

        await viewModel.SearchAsync();
        await SearchNowAsync(viewModel, "1");
        await viewModel.LoadMoreAsync();

        Assert.Equal(0, depth);

        // 入れ子にしない。表示側は真偽値 1 つで足りる。
        Assert.Equal(1, maxDepth);
    }

    [Fact]
    public async Task DatabaseFailure_IsAlsoWrappedInAnUpdate()
    {
        // 一覧を触る経路は全て囲う。ここを漏らすと表示が止まったままになる。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var viewModel = Create(repository);

        await viewModel.SearchAsync();

        var updates = new List<bool>();
        viewModel.ResultsUpdating += () => updates.Add(true);
        viewModel.ResultsUpdated += _ => updates.Add(false);

        repository.ThrowOnSearch = new InvalidOperationException("DB が壊れている");
        await viewModel.SearchAsync();

        Assert.Equal(MainViewStatus.DatabaseError, viewModel.Status);

        // 検索が例外で終わるので Apply は通らない。エラー処理側が開いて閉じる。
        Assert.Equal([true, false], updates);
    }

    // ---- 選択の移動----

    [Fact]
    public async Task MoveSelection_ClampsAtBothEnds()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt", @"C:\a\3.txt");
        var viewModel = Create(repository);
        await viewModel.SearchAsync();

        viewModel.MoveSelection(-1);
        Assert.Equal(0, viewModel.SelectedIndex);

        viewModel.MoveSelection(10);
        Assert.Equal(2, viewModel.SelectedIndex);
    }

    [Fact]
    public void MoveSelection_WithNoResultsKeepsNoSelection()
    {
        var viewModel = Create(new FakeRepository());

        viewModel.MoveSelection(1);

        Assert.Equal(-1, viewModel.SelectedIndex);
        Assert.False(viewModel.CanOpenSelected);
    }

    // ---- 開く----

    [Fact]
    public async Task Open_SuccessHidesTheWindow()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var viewModel = Create(repository);
        await viewModel.SearchAsync();

        var hidden = false;
        viewModel.HideRequested += () => hidden = true;

        var result = await viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);

        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        Assert.True(hidden);
        Assert.False(viewModel.IsOpenInProgress);
    }

    [Fact]
    public async Task Open_FailureKeepsTheWindowAndShowsTheReason()
    {
        // 失敗した場合はメインウィンドウを閉じない。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var viewModel = Create(repository, ExistenceResult.Missing);
        await viewModel.SearchAsync();

        var hidden = false;
        viewModel.HideRequested += () => hidden = true;

        var result = await viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.False(hidden);
        Assert.Equal(MainViewStatus.OpenFailed, viewModel.Status);
        Assert.Equal("対象が見つかりません: 1.txt", viewModel.StatusMessage);

        // 結果と選択は保持する。
        Assert.Single(viewModel.Results);
        Assert.Equal(0, viewModel.SelectedIndex);
    }

    [Fact]
    public async Task Open_ReleasesTheSuppressionEvenOnFailure()
    {
        // 抑止が解除されないまま残らないこと。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var viewModel = Create(repository, ExistenceResult.Inaccessible);
        await viewModel.SearchAsync();

        await viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);

        Assert.False(viewModel.IsOpenInProgress);
    }

    [Fact]
    public async Task Open_SuccessUpdatesLinkStateToExists()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var viewModel = Create(repository);
        await viewModel.SearchAsync();

        // link_state の更新は結果を待たない投げっぱなしだが、FakeRepository は同期で記録する。
        await viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);

        Assert.Contains((@"c:\a\1.txt", LinkState.Exists), repository.LinkStateUpdates);
    }

    [Fact]
    public async Task Open_NotFoundUpdatesLinkStateToMissing()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var viewModel = Create(repository, ExistenceResult.Missing);
        await viewModel.SearchAsync();

        // link_state の更新は結果を待たない投げっぱなしだが、FakeRepository は同期で記録する。
        await viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);

        Assert.Contains((@"c:\a\1.txt", LinkState.Missing), repository.LinkStateUpdates);
    }

    [Fact]
    public async Task Open_OtherFailuresDoNotUpdateLinkState()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var viewModel = Create(repository, ExistenceResult.Inaccessible);
        await viewModel.SearchAsync();

        // link_state の更新は結果を待たない投げっぱなしだが、FakeRepository は同期で記録する。
        await viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);

        Assert.Empty(repository.LinkStateUpdates);
    }

    [Fact]
    public async Task Open_ReadOnlyModeDoesNotWriteLinkState()
    {
        // 読み取り専用では link_state を更新しない。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var viewModel = Create(repository);
        viewModel.IsReadOnly = true;
        await viewModel.SearchAsync();

        // link_state の更新は結果を待たない投げっぱなしだが、FakeRepository は同期で記録する。
        await viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);

        Assert.Empty(repository.LinkStateUpdates);
    }

    [Fact]
    public async Task Open_WithNoSelectionDoesNothing()
    {
        var viewModel = Create(new FakeRepository());

        var result = await viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);

        // **失敗ではなく「何もしない」**。
        // 失敗を返すと、押していない操作のエラーが画面に出せてしまう。
        Assert.Null(result);
        Assert.False(viewModel.IsOpenInProgress);
    }

    // ---- 位置指定で開く（Alt+1〜Alt+5）----

    [Theory]
    [InlineData(1, @"C:\a\1.txt")]
    [InlineData(3, @"C:\a\3.txt")]
    [InlineData(5, @"C:\a\5.txt")]
    public async Task OpenAt_OpensTheItemAtThatPosition(int position, string expected)
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt", @"C:\a\3.txt", @"C:\a\4.txt", @"C:\a\5.txt");
        var viewModel = Create(repository);
        await viewModel.SearchAsync();

        var result = await viewModel.OpenAtAsync(position);

        Assert.True(result!.Succeeded);
        Assert.Equal(expected, viewModel.Results[position - 1].TargetPath);
        Assert.Equal(position - 1, viewModel.SelectedIndex);
    }

    [Fact]
    public async Task OpenAt_IgnoresTheCurrentSelection()
    {
        // 選択がどこにあっても、対象は一覧の先頭から数えた位置で決まる。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt", @"C:\a\3.txt");
        var viewModel = Create(repository);
        await viewModel.SearchAsync();

        viewModel.SelectedIndex = 2;
        await viewModel.OpenAtAsync(1);

        Assert.Equal(0, viewModel.SelectedIndex);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public async Task OpenAt_WithFewerResultsDoesNothing(int position)
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");
        var viewModel = Create(repository);
        await viewModel.SearchAsync();

        var hidden = false;
        viewModel.HideRequested += () => hidden = true;

        Assert.Null(await viewModel.OpenAtAsync(position));

        // エラーも出さない。選択も動かさない。
        Assert.False(hidden);
        Assert.Equal(0, viewModel.SelectedIndex);
        Assert.Null(viewModel.StatusMessage);
        Assert.NotEqual(MainViewStatus.OpenFailed, viewModel.Status);
    }

    [Fact]
    public async Task OpenAt_WithNoResultsDoesNothing()
    {
        var viewModel = Create(new FakeRepository());
        await viewModel.SearchAsync();

        Assert.Null(await viewModel.OpenAtAsync(1));
        Assert.Equal(-1, viewModel.SelectedIndex);
    }

    [Fact]
    public async Task OpenAt_FailureKeepsTheWindowAndSelectsTheFailedRow()
    {
        // 失敗時のエラー表示と網掛けの行を一致させる。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt", @"C:\a\3.txt");
        var viewModel = Create(repository, ExistenceResult.Missing);
        await viewModel.SearchAsync();

        var hidden = false;
        viewModel.HideRequested += () => hidden = true;

        var result = await viewModel.OpenAtAsync(2);

        Assert.False(result!.Succeeded);
        Assert.False(hidden);
        Assert.Equal(1, viewModel.SelectedIndex);
        Assert.Equal(MainViewStatus.OpenFailed, viewModel.Status);
        Assert.Equal("対象が見つかりません: 2.txt", viewModel.StatusMessage);
    }

    [Fact]
    public async Task OpenAt_TargetsTheFirstFiveEvenAfterLoadMore()
    {
        // 追加読み込みで 11 件目以降が増えても、Alt+1〜5 が指す先は変わらない。
        var repository = new FakeRepository();
        repository.Seed([.. Enumerable.Range(0, 40).Select(i => $@"C:\a\{i:D3}.txt")]);
        var viewModel = Create(repository);
        await viewModel.SearchAsync();
        await viewModel.LoadMoreAsync();

        Assert.Equal(30, viewModel.Results.Count);

        await viewModel.OpenAtAsync(5);

        Assert.Equal(4, viewModel.SelectedIndex);
        Assert.Equal(@"C:\a\004.txt", viewModel.Results[4].TargetPath);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task OpenAt_RejectsPositionsBelowOne(int position)
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var viewModel = Create(repository);
        await viewModel.SearchAsync();

        Assert.Null(await viewModel.OpenAtAsync(position));
    }

    // ---- 先読み----

    [Fact]
    public async Task Preload_LeavesTheListReadyForTheNextShow()
    {
        // 直前の検索語で絞った一覧を残したまま表示すると、再検索が返るまで古い結果が見える。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt", @"C:\a\予算.xlsx");
        var viewModel = Create(repository);

        await SearchNowAsync(viewModel, "予算");
        Assert.Single(viewModel.Results);

        await viewModel.PreloadAsync();

        // 検索欄が空に戻った状態の内容になっている。
        Assert.Equal(3, viewModel.Results.Count);
        Assert.Equal(string.Empty, viewModel.SearchText);
        Assert.True(viewModel.IsPreloaded);
    }

    [Fact]
    public void Preload_IsNotReadyBeforeItRuns()
    {
        Assert.False(Create(new FakeRepository()).IsPreloaded);
    }

    [Fact]
    public async Task Preload_IsInvalidatedByASearch()
    {
        // 利用者が検索したら、一覧はもう「初期表示の内容」ではない。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");
        var viewModel = Create(repository);

        await viewModel.PreloadAsync();
        Assert.True(viewModel.IsPreloaded);

        await SearchNowAsync(viewModel, "1");

        Assert.False(viewModel.IsPreloaded);
    }

    [Fact]
    public async Task Preload_IsInvalidatedWhenTheDatabaseChanges()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var viewModel = Create(repository);
        await viewModel.PreloadAsync();

        viewModel.InvalidatePreload();

        Assert.False(viewModel.IsPreloaded);
    }

    [Fact]
    public async Task Preload_PicksUpRecordsAddedSinceTheLastShow()
    {
        // 常駐中に同期が書き込んだ分を、表示より前に取り込んでおく。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var viewModel = Create(repository);
        await viewModel.PreloadAsync();

        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");
        await viewModel.PreloadAsync();

        Assert.Equal(2, viewModel.Results.Count);
    }

    [Fact]
    public async Task Preload_KeepsTheSelectionAtTheTop()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");
        var viewModel = Create(repository);

        await viewModel.PreloadAsync();

        Assert.Equal(0, viewModel.SelectedIndex);
    }

    // ---- 検索キーワードの保持と Esc----

    [Fact]
    public async Task ByDefault_TheSearchTextIsClearedOnReopen()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");
        var viewModel = Create(repository);
        await SearchNowAsync(viewModel, "1");

        viewModel.NotifyHidden();
        await viewModel.PrepareForShowAsync();

        Assert.Equal(string.Empty, viewModel.SearchText);
        Assert.Equal(string.Empty, viewModel.TextForNextShow);
    }

    [Fact]
    public async Task KeepSearchTextOnReopen_RestoresTheSameKeyword()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");
        var viewModel = Create(repository);
        viewModel.KeepSearchTextOnReopen = true;

        await SearchNowAsync(viewModel, "1");
        viewModel.NotifyHidden();
        await viewModel.PrepareForShowAsync();

        Assert.Equal("1", viewModel.SearchText);
    }

    [Fact]
    public async Task KeepSearchTextOnReopen_MakesThePreloadUseThatKeyword()
    {
        // 先読みが用意する内容と、表示時に出る内容を一致させる。
        // ずれると設定を入れた利用者にだけちらつきが戻る。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt", @"C:\a\3.txt");
        var viewModel = Create(repository);
        viewModel.KeepSearchTextOnReopen = true;

        await SearchNowAsync(viewModel, "2");
        viewModel.NotifyHidden();
        await viewModel.PreloadAsync();

        Assert.Equal("2", viewModel.SearchText);
        Assert.Equal(@"C:\a\2.txt", Assert.Single(viewModel.Results).TargetPath);
        Assert.True(viewModel.IsPreloaded);
    }

    [Fact]
    public async Task KeepSearchTextOnReopen_IsOverriddenByASuccessfulOpen()
    {
        // 開けた時点でその検索は終わっているため、
        // 設定が有効でも検索語を捨てる。先読みも再表示も初期表示の内容に戻る。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");
        var viewModel = Create(repository);
        viewModel.KeepSearchTextOnReopen = true;

        await SearchNowAsync(viewModel, "1");
        var result = await viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);

        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        Assert.Equal(string.Empty, viewModel.SearchText);

        viewModel.NotifyHidden();
        Assert.Equal(string.Empty, viewModel.TextForNextShow);

        await viewModel.PrepareForShowAsync();
        Assert.Equal(string.Empty, viewModel.SearchText);
    }

    [Fact]
    public async Task KeepSearchTextOnReopen_SurvivesAFailedOpen()
    {
        // 失敗したときは画面を閉じないので、検索語も結果も残す。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");
        var viewModel = Create(repository, ExistenceResult.Missing);
        viewModel.KeepSearchTextOnReopen = true;

        await SearchNowAsync(viewModel, "1");
        var result = await viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);

        Assert.NotNull(result);
        Assert.False(result.Succeeded);
        Assert.Equal("1", viewModel.SearchText);

        // 失敗では閉じないが、その後フォーカスを失って閉じた場合は持ち越す。
        viewModel.NotifyHidden();
        Assert.Equal("1", viewModel.TextForNextShow);
    }

    [Fact]
    public async Task ASuccessfulOpen_MakesThePreloadFallBackToTheInitialListing()
    {
        // 検索語を捨てた後の先読みは、設定に関わらず初期表示の一覧を用意する。
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt", @"C:\a\3.txt");
        var viewModel = Create(repository);
        viewModel.KeepSearchTextOnReopen = true;

        await SearchNowAsync(viewModel, "2");
        await viewModel.OpenSelectedAsync(OpenMode.DefaultApplication);
        await viewModel.PreloadAsync();

        Assert.Equal(3, viewModel.Results.Count);
        Assert.True(viewModel.IsPreloaded);
    }

    [Fact]
    public async Task WithoutTheSetting_ThePreloadFallsBackToTheInitialListing()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt", @"C:\a\3.txt");
        var viewModel = Create(repository);

        await SearchNowAsync(viewModel, "2");
        await viewModel.PreloadAsync();

        Assert.Equal(string.Empty, viewModel.SearchText);
        Assert.Equal(3, viewModel.Results.Count);
    }

    [Fact]
    public async Task Escape_ClearsTheKeywordOnlyWhenEnabled()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var time = new ManualTimeProvider();
        var viewModel = Create(repository, time: time);

        await SearchNowAsync(viewModel, "メモ");

        // 既定は無効。閉じる側へ回す。
        Assert.False(viewModel.TryClearSearchText());
        Assert.Equal("メモ", viewModel.SearchText);

        viewModel.ClearSearchTextWithEscape = true;

        Assert.True(viewModel.TryClearSearchText());
        Assert.Equal(string.Empty, viewModel.SearchText);
    }

    [Fact]
    public void Escape_WithAnEmptyKeywordFallsThroughToClosing()
    {
        // 空なら消すものが無い。Esc の連打で必ず閉じられる。
        var viewModel = Create(new FakeRepository());
        viewModel.ClearSearchTextWithEscape = true;

        Assert.False(viewModel.TryClearSearchText());
    }

    [Fact]
    public void ApplyGeneralSettings_ReflectsEveryItem()
    {
        // 反映する場所が 3 か所あるため、入口を 1 つに畳んである。項目を増やしたら必ずここへ足す。
        var viewModel = Create(new FakeRepository());

        viewModel.ApplyGeneralSettings(new Core.Settings.GeneralSettings
        {
            FilesOnlyByDefault = false,
            SearchFullPath = false,
            KeepSearchTextOnReopen = true,
            ClearSearchTextWithEscape = true,
        });

        Assert.False(viewModel.FilesOnlyByDefault);
        Assert.False(viewModel.SearchFullPath);
        Assert.True(viewModel.KeepSearchTextOnReopen);
        Assert.True(viewModel.ClearSearchTextWithEscape);
    }

    [Fact]
    public async Task SearchFullPath_IsPassedToTheQuery()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt");
        var viewModel = Create(repository);
        viewModel.SearchFullPath = false;

        await SearchNowAsync(viewModel, "メモ");

        Assert.Equal(TermTarget.NameOnly, Assert.Single(repository.Queries).Target);
    }

    // ---- DB エラー----

    [Fact]
    public async Task DatabaseFailure_ClearsResultsAndShowsTheMessage()
    {
        var repository = new FakeRepository { ThrowOnSearch = new InvalidOperationException("db") };
        var viewModel = Create(repository);

        await viewModel.SearchAsync();

        Assert.Equal(MainViewStatus.DatabaseError, viewModel.Status);
        Assert.Empty(viewModel.Results);
        Assert.Contains("データベースを読み込めません", viewModel.StatusMessage!, StringComparison.Ordinal);
    }

    // ---- /setting ----

    [Fact]
    public async Task SettingCommand_RaisesSettingsRequested()
    {
        var repository = new FakeRepository();
        var time = new ManualTimeProvider();
        var viewModel = Create(repository, time: time);

        var requested = false;
        viewModel.SettingsRequested += () => requested = true;

        viewModel.OnSearchTextChanged("/setting");
        await SettleAsync(viewModel, time);

        Assert.True(requested);
        Assert.Empty(repository.Queries);
    }

    // ---- 再表示----

    [Fact]
    public async Task PrepareForShow_ClearsInputAndSelectsTheFirstItem()
    {
        var repository = new FakeRepository();
        repository.Seed(@"C:\a\1.txt", @"C:\a\2.txt");
        var viewModel = Create(repository);
        await viewModel.SearchAsync();
        viewModel.MoveSelection(1);

        await viewModel.PrepareForShowAsync();

        Assert.Equal(string.Empty, viewModel.SearchText);
        Assert.Equal(0, viewModel.SelectedIndex);
        Assert.Equal(MainViewStatus.Initial, viewModel.Status);
    }

    [Fact]
    public async Task PrepareForShow_ShowsReadOnlyNotice()
    {
        // 読み取り専用モードは DB のスキーマ版が新しい旨を常時表示する。
        var viewModel = Create(new FakeRepository());
        viewModel.IsReadOnly = true;

        await viewModel.PrepareForShowAsync();

        Assert.Equal(Messages.ReadOnlyMode, viewModel.StatusMessage);
    }
}
