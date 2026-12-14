using System.Globalization;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Spellbook.App.ViewModels;
using Spellbook.Core.Csv;
using Spellbook.Core.Domain;
using Windows.Storage.Pickers;

namespace Spellbook.App;

/// <summary>
/// お気に入りの管理（要件「お気に入り」の管理画面）。
/// </summary>
/// <remarks>
/// <para>
/// 設定画面ともメイン画面とも別のウィンドウにする。同時に 1 つだけ開く（呼び出し側の責務）。
/// 非表示の指定（<see cref="HiddenRulesWindow"/>）と同じ位置づけ。
/// </para>
/// <para>
/// **このウィンドウはファイルシステムへ触れない。**選択ダイアログでパスを受け取るだけで、
/// 登録時に対象の存在は確かめない（要件）。
/// </para>
/// </remarks>
public sealed partial class FavoritesWindow : Window
{
    private readonly FavoritesManagerViewModel _viewModel;

    public FavoritesWindow(FavoritesManagerViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

        InitializeComponent();
        Title = "お気に入り";
        ResizeToDefault();

        // 設定画面と同じ見た目にする。ここを忘れると、開いた先だけ
        // タイトルバーが白いままで、アイコンも既定のものになる。
        WindowChrome.Apply(this);

        EntryList.ItemsSource = _viewModel.Entries;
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

        if (appWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
        }

        appWindow.Resize(new Windows.Graphics.SizeInt32(
            RowPresentation.ScaleForWindow(handle, 820),
            RowPresentation.ScaleForWindow(handle, 600)));
    }

    /// <summary>
    /// ボタンの押せる／押せないと、件数・状態の表示を合わせる。
    /// </summary>
    /// <remarks>
    /// **端で押せないボタンは消さずに淡くする**。
    /// 消すと残りが左へ詰まり、同じボタンが押すたびに違う場所へ来る。
    /// </remarks>
    private void Refresh()
    {
        if (EntryList.SelectedIndex != _viewModel.SelectedIndex)
        {
            EntryList.SelectedIndex = _viewModel.SelectedIndex;
        }

        AddButton.IsEnabled = _viewModel.CanEdit;
        ImportButton.IsEnabled = _viewModel.CanEdit;
        ExportButton.IsEnabled = !_viewModel.IsBusy && _viewModel.Entries.Count > 0;

        EditButton.IsEnabled = _viewModel.CanModifySelection;
        RemoveButton.IsEnabled = _viewModel.CanModifySelection;
        MoveUpButton.IsEnabled = _viewModel.CanMoveUp;
        MoveDownButton.IsEnabled = _viewModel.CanMoveDown;

        CountText.Text = string.Create(CultureInfo.CurrentCulture, $"{_viewModel.Entries.Count} 件");
        StatusText.Text = _viewModel.StatusMessage ?? string.Empty;

        EmptyText.Visibility = _viewModel.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        _viewModel.SelectedIndex = EntryList.SelectedIndex;

    /// <summary>ダブルクリックは「編集…」と同じ。</summary>
    private void OnListDoubleTapped(object sender, DoubleTappedRoutedEventArgs e) =>
        OnEditClick(sender, new RoutedEventArgs());

    // ---- 追加・編集・削除 ----

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        if (await ShowEditorAsync(null) is not { } input)
        {
            return;
        }

        await _viewModel.AddAsync(input.DisplayName, input.TargetPath, input.TargetKind, input.Tags)
            .ConfigureAwait(true);
        Refresh();
    }

    private async void OnEditClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is not { } current || await ShowEditorAsync(current) is not { } input)
        {
            return;
        }

        await _viewModel.UpdateSelectedAsync(
            input.DisplayName, input.TargetPath, input.TargetKind, input.Tags).ConfigureAwait(true);
        Refresh();
    }

    private async void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is not { } current)
        {
            return;
        }

        // **消す前に確かめる。**取り消せない操作で、表示名しか手がかりが残らない。
        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "お気に入りを削除",
            Content = $"「{current.DisplayName}」を削除します。対象のファイルやフォルダは消えません。",
            PrimaryButtonText = "削除",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await confirm.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        await _viewModel.RemoveSelectedAsync().ConfigureAwait(true);
        Refresh();
    }

    private async void OnMoveUpClick(object sender, RoutedEventArgs e)
    {
        await _viewModel.MoveSelectedAsync(-1).ConfigureAwait(true);
        Refresh();
    }

    private async void OnMoveDownClick(object sender, RoutedEventArgs e)
    {
        await _viewModel.MoveSelectedAsync(1).ConfigureAwait(true);
        Refresh();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    // ---- 追加・編集のダイアログ----

    /// <summary>入力された内容。</summary>
    private sealed record EditorInput(
        string DisplayName,
        string TargetPath,
        TargetKind TargetKind,
        IReadOnlyList<string> Tags);

    /// <summary>
    /// 追加と編集で同じ形のダイアログを出す。
    /// </summary>
    /// <param name="current">編集なら元の 1 件。追加なら <c>null</c>。</param>
    /// <returns>入力。取り消されたら <c>null</c>。</returns>
    private async Task<EditorInput?> ShowEditorAsync(FavoriteEntry? current)
    {
        var nameBox = new TextBox
        {
            Header = "表示名",
            PlaceholderText = "ファイル名ではなく、自分が探すときの名前",
            Text = current?.DisplayName ?? string.Empty,
        };

        var pathBox = new TextBox
        {
            Header = "パス",
            Text = current?.TargetPath ?? string.Empty,
        };

        // **種別は利用者に決めてもらう**。登録時に対象へ触れない以上、
        // パスからファイルかフォルダかを判定できない。
        var fileOption = new RadioButton { Content = "ファイル", IsChecked = current?.IsFolder != true };
        var folderOption = new RadioButton { Content = "フォルダ", IsChecked = current?.IsFolder == true };

        var tagsBox = new TextBox
        {
            Header = "タグ（任意。「,」で区切る）",
            Text = string.Join(", ", current?.Tags ?? []),
        };

        var browseFile = new Button { Content = "ファイルを選ぶ…" };
        var browseFolder = new Button { Content = "フォルダを選ぶ…" };

        browseFile.Click += async (_, _) =>
        {
            if (await PickFileAsync() is { } path)
            {
                pathBox.Text = path;
                fileOption.IsChecked = true;
            }
        };

        browseFolder.Click += async (_, _) =>
        {
            if (await PickFolderAsync() is { } path)
            {
                pathBox.Text = path;
                folderOption.IsChecked = true;
            }
        };

        var body = new StackPanel { Spacing = 12, Width = 460 };
        body.Children.Add(nameBox);
        body.Children.Add(pathBox);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(browseFile);
        buttons.Children.Add(browseFolder);
        body.Children.Add(buttons);

        var kinds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        kinds.Children.Add(fileOption);
        kinds.Children.Add(folderOption);
        body.Children.Add(kinds);

        body.Children.Add(tagsBox);

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = current is null ? "お気に入りを追加" : "お気に入りを編集",
            Content = body,
            PrimaryButtonText = "保存",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Primary,
        };

        // **空のままでは保存させない。**表示名とパスはどちらも必須（要件）。
        void UpdateSaveState(object? _ = null, object? __ = null) =>
            dialog.IsPrimaryButtonEnabled =
                !string.IsNullOrWhiteSpace(nameBox.Text) && !string.IsNullOrWhiteSpace(pathBox.Text);

        nameBox.TextChanged += (_, _) => UpdateSaveState();
        pathBox.TextChanged += (_, _) => UpdateSaveState();
        UpdateSaveState();

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return null;
        }

        return new EditorInput(
            nameBox.Text.Trim(),
            pathBox.Text.Trim(),
            folderOption.IsChecked == true ? TargetKind.Folder : TargetKind.File,
            SplitTags(tagsBox.Text));
    }

    /// <summary>
    /// 入力欄のタグを分ける。
    /// </summary>
    /// <remarks>
    /// 区切りは「,」と「、」。**重複と表記ゆれの整理は <c>FavoriteTags</c> が行う**ので、
    /// ここでは分けるだけにする（規則を 2 か所に置かない）。
    /// </remarks>
    private static IReadOnlyList<string> SplitTags(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split([',', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // ---- 読み込みと書き出し（要件「お気に入り」の管理画面）----

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker { SuggestedFileName = "spellbook-favorites" };
        picker.FileTypeChoices.Add("CSV", [".csv"]);
        InitializeWithWindow(picker);

        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        try
        {
            var text = FavoriteCsv.Write([.. _viewModel.Entries]);

            // UTF-8（要件）。BOM は付けない（Recent Files の CSV と揃える）。
            await File.WriteAllTextAsync(file.Path, text, new UTF8Encoding(false)).ConfigureAwait(true);

            ShowStatus(Messages.FavoriteExportSucceeded(_viewModel.Entries.Count));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus(Messages.FavoriteExportFailed(ex.Message));
        }
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".csv");
        InitializeWithWindow(picker);

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        string text;
        try
        {
            text = await File.ReadAllTextAsync(file.Path, Encoding.UTF8).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus(Messages.FavoriteImportFailed(ex.Message));
            return;
        }

        // **解析に失敗したら 1 件も変更しない**（要件）。読み終えてから入れ替える。
        if (!FavoriteCsv.TryRead(text, out var entries, out var error))
        {
            ShowStatus(Messages.FavoriteImportFailed(FormatCsvError(error)));
            return;
        }

        // 全件を置き換える。**追記ではない。**書き出したものを戻す操作なので、
        // 混ぜると同じ登録が二重に増える。
        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "お気に入りを読み込み",
            Content = string.Create(
                CultureInfo.CurrentCulture,
                $"いまの {_viewModel.Entries.Count} 件を、読み込んだ {entries.Count} 件で置き換えます。"),
            PrimaryButtonText = "置き換える",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await confirm.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        await _viewModel.ReplaceAllAsync(entries).ConfigureAwait(true);
        Refresh();

        if (_viewModel.StatusMessage is null)
        {
            ShowStatus(Messages.FavoriteImportSucceeded(entries.Count));
        }
    }

    /// <summary>行番号まで添える。どこを直せばよいか分からないと直せない。</summary>
    private static string FormatCsvError(CsvValidationError? error) =>
        error is null
            ? "内容を読み取れませんでした。"
            : string.Create(CultureInfo.CurrentCulture, $"{error.LineNumber} 行目: {error.Detail}");

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
        CountText.Text = string.Create(CultureInfo.CurrentCulture, $"{_viewModel.Entries.Count} 件");
    }

    private void InitializeWithWindow(object picker)
    {
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, handle);
    }

    private async Task<string?> PickFileAsync()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow(picker);

        return (await picker.PickSingleFileAsync())?.Path;
    }

    private async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker();

        // FileTypeFilter を空のままにすると PickSingleFolderAsync が例外を投げる。
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow(picker);

        return (await picker.PickSingleFolderAsync())?.Path;
    }
}
