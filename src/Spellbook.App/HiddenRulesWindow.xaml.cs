using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Spellbook.App.ViewModels;
using Spellbook.Core.Domain;
using Windows.Storage.Pickers;

namespace Spellbook.App;

/// <summary>
/// 非表示の指定の一覧。
/// </summary>
/// <remarks>
/// <para>
/// 設定画面ともメイン画面とも別のウィンドウにする。同時に 1 つだけ開く（呼び出し側の責務）。
/// </para>
/// <para>
/// 設定画面に埋め込まない。指定は数百件まで育ち得るため絞り込みが要り、
/// それは設定画面の 1 セクションに収まる要素ではない。
/// </para>
/// </remarks>
public sealed partial class HiddenRulesWindow : Window
{
    private readonly HiddenRulesViewModel _viewModel;
    private readonly ObservableCollection<HiddenRuleRow> _rows = [];

    public HiddenRulesWindow(HiddenRulesViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

        InitializeComponent();
        Title = "非表示の指定";
        ResizeToDefault();

        // 設定画面と同じ見た目にする。ここを忘れると、開いた先だけ
        // タイトルバーが白いままで、アイコンも既定のものになる。
        WindowChrome.Apply(this);

        RuleList.ItemsSource = _rows;
        _viewModel.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Refresh);

        _ = LoadAsync();
    }

    /// <summary>閉じられたことを呼び出し側へ知らせる（メイン画面の一覧を読み直させる）。</summary>
    public event Action? ClosedByUser;

    internal void NotifyClosed() => ClosedByUser?.Invoke();

    private async Task LoadAsync()
    {
        await _viewModel.LoadAsync().ConfigureAwait(true);
        Refresh();
    }

    /// <summary>既定のサイズにする。指定しないとモニタいっぱいに開く。</summary>
    private void ResizeToDefault()
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(handle);
        var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(windowId);

        if (appWindow.GetOverlappedPresenter() is { } presenter)
        {
            // 設定画面と同じ扱い。最小化・最大化を両方落として「閉じる」だけにする。
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
        }

        appWindow.Resize(new Windows.Graphics.SizeInt32(
            RowPresentation.ScaleForWindow(handle, 720),
            RowPresentation.ScaleForWindow(handle, 560)));
    }

    private void Refresh()
    {
        _rows.Clear();
        foreach (var rule in _viewModel.Rules)
        {
            _rows.Add(new HiddenRuleRow(
                rule,
                rule.Scope == HiddenScope.Subtree ? "フォルダ配下" : "ファイル",
                rule.Path,
                rule.CreatedAt.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture)));
        }

        AddFolderButton.IsEnabled = _viewModel.CanEdit;

        var shown = _rows.Count;
        var total = _viewModel.TotalCount;

        CountText.Text = _viewModel.StatusMessage
            ?? (shown == total
                ? string.Create(CultureInfo.CurrentCulture, $"{total} 件")
                : string.Create(CultureInfo.CurrentCulture, $"{shown} 件を表示（全 {total} 件）"));

        // 絞り込みで消えたのか、そもそも指定が無いのかを言い分ける。
        EmptyText.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = total == 0
            ? "非表示の指定はありません。詳細パネルの「この対象を非表示」か、上の「フォルダを追加…」で足せます。"
            : "絞り込みに一致する指定がありません。";
    }

    private async void OnFilterChanged(object sender, TextChangedEventArgs e)
    {
        _viewModel.PathFilter = FilterBox.Text;
        await LoadAsync().ConfigureAwait(true);
    }

    private async void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();

        // FileTypeFilter を空のままにすると PickSingleFolderAsync が例外を投げる。
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow(picker);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is null)
        {
            return;
        }

        await _viewModel.AddFolderAsync(folder.Path).ConfigureAwait(true);
        Refresh();
    }

    private async void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: HiddenRuleRow row })
        {
            return;
        }

        await _viewModel.RemoveAsync(row.Rule).ConfigureAwait(true);
        Refresh();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void InitializeWithWindow(object picker)
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
    }
}

/// <summary>
/// 一覧の 1 行。表示用の文字列まで作って渡す。
/// </summary>
/// <remarks>
/// <see cref="HiddenRule"/> を直接束縛しないのは、種別と日付の書式を XAML 側の
/// コンバータに散らさないため。行の見た目に必要な形はここで揃える。
/// </remarks>
public sealed record HiddenRuleRow(HiddenRule Rule, string ScopeText, string Path, string CreatedText)
{
    /// <summary>
    /// スクリーンリーダーへ読ませる文字列。画面の並びと同じ「種別、パス、登録日」。
    /// </summary>
    public string AutomationName => $"{ScopeText}、{Path}、{CreatedText}";
}
