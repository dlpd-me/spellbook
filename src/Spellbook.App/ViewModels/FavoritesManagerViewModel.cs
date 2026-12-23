using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Core.Domain;
using Spellbook.Core.Repositories;

namespace Spellbook.App.ViewModels;

/// <summary>
/// お気に入りの管理ウィンドウの状態（要件「お気に入り」の管理画面）。
/// </summary>
/// <remarks>
/// 設定画面に埋め込まず別ウィンドウにするのは、非表示の指定と同じ理由。
/// 一覧と追加・編集・削除・並び替え・入出力が要り、設定画面の 1 セクションには収まらない。
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed partial class FavoritesManagerViewModel : INotifyPropertyChanged
{
    private readonly IFavoriteRepository _repository;
    private readonly ILogger _logger;

    private string? _statusMessage;
    private bool _isBusy;
    private int _selectedIndex = -1;

    public FavoritesManagerViewModel(
        IFavoriteRepository repository,
        ILogger<FavoritesManagerViewModel>? logger = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _logger = logger ?? NullLogger<FavoritesManagerViewModel>.Instance;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>いま出している登録。**並びは利用者が決めた順**。</summary>
    public ObservableCollection<FavoriteEntry> Entries { get; } = [];

    /// <summary>読み取り専用の DB では編集できない。</summary>
    public bool IsReadOnly { get; set; }

    /// <summary>読み書きの実行中。二重操作を防ぐ。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
            {
                RaiseCommandStates();
            }
        }
    }

    /// <summary>編集を受け付けられるか。</summary>
    public bool CanEdit => !IsReadOnly && !IsBusy;

    /// <summary>選んでいる行。何も選んでいなければ <c>-1</c>。</summary>
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (Set(ref _selectedIndex, value))
            {
                OnPropertyChanged(nameof(Selected));
                RaiseCommandStates();
            }
        }
    }

    public FavoriteEntry? Selected =>
        SelectedIndex >= 0 && SelectedIndex < Entries.Count ? Entries[SelectedIndex] : null;

    /// <summary>編集と削除が押せるか。</summary>
    public bool CanModifySelection => CanEdit && Selected is not null;

    /// <summary>
    /// 上へ動かせるか。**端では押せないボタンを消さずに淡くする**。
    /// </summary>
    public bool CanMoveUp => CanEdit && SelectedIndex > 0;

    /// <summary>下へ動かせるか。</summary>
    public bool CanMoveDown => CanEdit && SelectedIndex >= 0 && SelectedIndex < Entries.Count - 1;

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => Set(ref _statusMessage, value);
    }

    /// <summary>1 件も登録が無いか。空の案内を出すかの判定に使う。</summary>
    public bool IsEmpty => Entries.Count == 0;

    /// <summary>一覧を読み直す。</summary>
    /// <param name="selectId">読み直した後に選ぶ <c>id</c>。見つからなければ選択を保つ。</param>
    public async Task LoadAsync(long selectId = 0, CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            var entries = await _repository.ListAsync(cancellationToken).ConfigureAwait(true);

            Entries.Clear();
            foreach (var entry in entries)
            {
                Entries.Add(entry);
            }

            StatusMessage = null;
            SelectAfterLoad(selectId);
            OnPropertyChanged(nameof(IsEmpty));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "お気に入りを読み込めませんでした。");
            StatusMessage = Messages.FavoriteLoadFailure;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 1 件足す。
    /// </summary>
    /// <remarks>
    /// **対象の存在は確かめない**（要件）。まだ無い場所を先回りして登録できる必要がある。
    /// 非表示の指定と同じ扱い。
    /// </remarks>
    public async Task<bool> AddAsync(
        string displayName,
        string targetPath,
        TargetKind targetKind,
        IEnumerable<string>? tags = null,
        CancellationToken cancellationToken = default)
    {
        if (!CanEdit || string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(targetPath))
        {
            return false;
        }

        var entry = FavoriteEntry.Create(displayName, targetPath, targetKind, tags);

        long id;
        IsBusy = true;
        try
        {
            id = (await _repository.AddAsync(entry, cancellationToken).ConfigureAwait(true)).Id;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "お気に入りを追加できませんでした: {Path}", targetPath);
            StatusMessage = Messages.FavoriteSaveFailure;
            return false;
        }
        finally
        {
            IsBusy = false;
        }

        // 足した行を選んでおく。続けて並び替えたいことが多い。
        await LoadAsync(id, cancellationToken).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// 選んでいる 1 件を書き換える。
    /// </summary>
    /// <remarks>**並びは変えない**。編集で位置が動くと、直した覚えのない場所へ移る。</remarks>
    public async Task<bool> UpdateSelectedAsync(
        string displayName,
        string targetPath,
        TargetKind targetKind,
        IEnumerable<string>? tags = null,
        CancellationToken cancellationToken = default)
    {
        if (!CanModifySelection || Selected is not { } current
            || string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(targetPath))
        {
            return false;
        }

        // **`is_missing` は引き継ぐ。**編集は「開こうとした」ことではないので、
        // 記録を消してよい根拠が無い。パスを直したかどうかもここでは確かめない（要件）。
        var updated = FavoriteEntry.Create(
            displayName, targetPath, targetKind, tags, current.SortOrder, current.Id, current.IsMissing);

        IsBusy = true;
        try
        {
            if (!await _repository.UpdateAsync(updated, cancellationToken).ConfigureAwait(true))
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "お気に入りを更新できませんでした: {Path}", targetPath);
            StatusMessage = Messages.FavoriteSaveFailure;
            return false;
        }
        finally
        {
            IsBusy = false;
        }

        await LoadAsync(current.Id, cancellationToken).ConfigureAwait(true);
        return true;
    }

    /// <summary>選んでいる 1 件を消す。</summary>
    public async Task<bool> RemoveSelectedAsync(CancellationToken cancellationToken = default)
    {
        if (!CanModifySelection || Selected is not { } current)
        {
            return false;
        }

        // 消した後は同じ位置の行を選ぶ。末尾を消したときは 1 つ手前。
        var position = SelectedIndex;

        IsBusy = true;
        try
        {
            if (!await _repository.RemoveAsync(current.Id, cancellationToken).ConfigureAwait(true))
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "お気に入りを削除できませんでした: {Path}", current.TargetPath);
            StatusMessage = Messages.FavoriteSaveFailure;
            return false;
        }
        finally
        {
            IsBusy = false;
        }

        await LoadAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
        SelectedIndex = Entries.Count == 0 ? -1 : Math.Clamp(position, 0, Entries.Count - 1);
        return true;
    }

    /// <summary>
    /// 選んでいる 1 件を上下へ動かす。
    /// </summary>
    /// <remarks>
    /// **動かした行を選んだままにする。**位置で選び直すと、動かすたびに別の行へ移る。
    /// </remarks>
    public async Task<bool> MoveSelectedAsync(int delta, CancellationToken cancellationToken = default)
    {
        if (!CanEdit || Selected is not { } current)
        {
            return false;
        }

        if (delta < 0 ? !CanMoveUp : !CanMoveDown)
        {
            return false;
        }

        IsBusy = true;
        try
        {
            if (!await _repository.MoveAsync(current.Id, delta, cancellationToken).ConfigureAwait(true))
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "お気に入りの並びを変えられませんでした: {Path}", current.TargetPath);
            StatusMessage = Messages.FavoriteSaveFailure;
            return false;
        }
        finally
        {
            IsBusy = false;
        }

        await LoadAsync(current.Id, cancellationToken).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// 全件を置き換える（CSV の読み込み）。
    /// </summary>
    /// <remarks>
    /// **追記ではない。**書き出したものを戻す操作なので、混ぜると同じ登録が二重に増える。
    /// 解析に失敗した場合は呼び出し側がここへ来ないので、渡された時点で全件が揃っている（要件）。
    /// </remarks>
    public async Task<bool> ReplaceAllAsync(
        IReadOnlyList<FavoriteEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (!CanEdit)
        {
            return false;
        }

        IsBusy = true;
        try
        {
            await _repository.ReplaceAllAsync(entries, cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "お気に入りを読み込めませんでした。");
            StatusMessage = Messages.FavoriteSaveFailure;
            return false;
        }
        finally
        {
            IsBusy = false;
        }

        SelectedIndex = -1;
        await LoadAsync(cancellationToken: cancellationToken).ConfigureAwait(true);
        return true;
    }

    /// <summary>読み直した後に選ぶ行を決める。</summary>
    private void SelectAfterLoad(long selectId)
    {
        if (selectId != 0)
        {
            for (var i = 0; i < Entries.Count; i++)
            {
                if (Entries[i].Id == selectId)
                {
                    SelectedIndex = i;
                    return;
                }
            }
        }

        // 消えた行を選んだままにしない。範囲に収める。
        SelectedIndex = Entries.Count == 0
            ? -1
            : Math.Clamp(SelectedIndex < 0 ? 0 : SelectedIndex, 0, Entries.Count - 1);

        RaiseCommandStates();
    }

    private void RaiseCommandStates()
    {
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanModifySelection));
        OnPropertyChanged(nameof(CanMoveUp));
        OnPropertyChanged(nameof(CanMoveDown));
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
