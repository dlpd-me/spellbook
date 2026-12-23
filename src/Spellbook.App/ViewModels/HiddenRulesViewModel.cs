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
/// 非表示の指定の一覧ウィンドウの状態。
/// </summary>
/// <remarks>
/// 設定画面に埋め込まず別ウィンドウにしている。指定は数百件まで
/// 育ち得るため絞り込みが要り、それは設定画面の 1 セクションに収まる要素ではない。
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed partial class HiddenRulesViewModel : INotifyPropertyChanged
{
    private readonly IHiddenRuleRepository _repository;
    private readonly ILogger _logger;

    private string _pathFilter = string.Empty;
    private string? _statusMessage;
    private long _totalCount;
    private bool _isBusy;

    public HiddenRulesViewModel(
        IHiddenRuleRepository repository,
        ILogger<HiddenRulesViewModel>? logger = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _logger = logger ?? NullLogger<HiddenRulesViewModel>.Instance;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// いま出している指定。並びは指定した日の降順。
    /// </summary>
    public ObservableCollection<HiddenRule> Rules { get; } = [];

    /// <summary>読み取り専用の DB では追加・解除ができない。</summary>
    public bool IsReadOnly { get; set; }

    /// <summary>指定の総数。絞り込んでいても全体の件数を出す。</summary>
    public long TotalCount
    {
        get => _totalCount;
        private set => Set(ref _totalCount, value);
    }

    /// <summary>読み書きの実行中。二重操作を防ぐ。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (Set(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanEdit));
            }
        }
    }

    /// <summary>追加・解除を受け付けられるか。</summary>
    public bool CanEdit => !IsReadOnly && !IsBusy;

    /// <summary>パスの絞り込み。空なら全件。</summary>
    public string PathFilter
    {
        get => _pathFilter;
        set => Set(ref _pathFilter, value ?? string.Empty);
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => Set(ref _statusMessage, value);
    }

    /// <summary>絞り込んだ結果が 0 件か。空の案内を出すかの判定に使う。</summary>
    public bool IsEmpty => Rules.Count == 0;

    /// <summary>
    /// 一覧を読み直す。<see cref="PathFilter"/> を反映する。
    /// </summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            var rules = await _repository.ListAsync(PathFilter, cancellationToken).ConfigureAwait(true);
            var total = await _repository.CountAsync(cancellationToken).ConfigureAwait(true);

            Rules.Clear();
            foreach (var rule in rules)
            {
                Rules.Add(rule);
            }

            TotalCount = total;
            StatusMessage = null;
            OnPropertyChanged(nameof(IsEmpty));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "非表示の指定を読み込めませんでした。");
            StatusMessage = Messages.HiddenRuleLoadFailure;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// フォルダを配下ごと指定する。
    /// </summary>
    /// <param name="folderPath">選ばれたフォルダのパス。</param>
    /// <remarks>
    /// **Recent Files に現れる前のフォルダを先回りして指定できる唯一の経路。**
    /// 対象が実在するかは確かめない（要件の存在確認の禁止）。
    /// </remarks>
    public async Task<bool> AddFolderAsync(string folderPath, CancellationToken cancellationToken = default)
    {
        if (!CanEdit || string.IsNullOrWhiteSpace(folderPath))
        {
            return false;
        }

        IsBusy = true;
        try
        {
            await _repository.AddAsync(folderPath, HiddenScope.Subtree, cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "非表示の指定を追加できませんでした: {Path}", folderPath);
            StatusMessage = Messages.HiddenRuleAddFailure;
            return false;
        }
        finally
        {
            IsBusy = false;
        }

        await LoadAsync(cancellationToken).ConfigureAwait(true);
        return true;
    }

    /// <summary>
    /// 指定を 1 つ解除する。
    /// </summary>
    /// <remarks>
    /// 解除すると、該当していたレコードが表示へ戻る。ほかの指定にも該当するものは隠れたまま。
    /// </remarks>
    public async Task<bool> RemoveAsync(HiddenRule rule, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rule);

        if (!CanEdit)
        {
            return false;
        }

        IsBusy = true;
        try
        {
            if (!await _repository.RemoveAsync(rule.Id, cancellationToken).ConfigureAwait(true))
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "非表示の指定を解除できませんでした: {Path}", rule.Path);
            StatusMessage = Messages.HiddenRuleRemoveFailure;
            return false;
        }
        finally
        {
            IsBusy = false;
        }

        await LoadAsync(cancellationToken).ConfigureAwait(true);
        return true;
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
