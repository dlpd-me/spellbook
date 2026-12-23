using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Core.Domain;
using Spellbook.Core.Text;

namespace Spellbook.Platform.Windows.Shell;

/// <summary>「開く」の種類。</summary>
public enum OpenMode
{
    /// <summary>既定のアプリケーションで開く（<c>Enter</c>）。</summary>
    DefaultApplication,

    /// <summary>親フォルダを開いて対象を選択する（<c>Ctrl+Enter</c>）。</summary>
    ParentFolder,
}

/// <summary>プロセス起動の抽象。テストで差し替える。</summary>
public interface IProcessStarter
{
    void Start(ProcessStartInfo startInfo);
}

/// <summary><see cref="Process.Start(ProcessStartInfo)"/> をそのまま呼ぶ実装。</summary>
[SupportedOSPlatform("windows")]
public sealed class ProcessStarter : IProcessStarter
{
    public void Start(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        // 起動する外部プロセスの終了は待たない。
        using var process = Process.Start(startInfo);
    }
}

/// <summary>
/// ファイル・フォルダを開く。
/// </summary>
/// <remarks>
/// <para>
/// **存在確認は操作対象 1 件のみ。** これは要件の禁止事項に直結するため、
/// <see cref="ITargetExistenceProbe"/> の呼び出し回数をテストで検証している。
/// </para>
/// <para>対象ファイルの内容は読み書きしない。</para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class ShellLauncher
{
    private readonly ITargetExistenceProbe _probe;
    private readonly IProcessStarter _processStarter;
    private readonly IRecentDocumentRegistrar? _recentDocuments;
    private readonly ILogger _logger;

    /// <param name="recentDocuments">
    /// 開いた対象を Windows の「最近使った項目」へ登録する。
    /// **省略すると登録しない。**テストは既定のまま使い、実行した PC の履歴を汚さない。
    /// </param>
    public ShellLauncher(
        ITargetExistenceProbe probe,
        IProcessStarter? processStarter = null,
        ILogger<ShellLauncher>? logger = null,
        IRecentDocumentRegistrar? recentDocuments = null)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _processStarter = processStarter ?? new ProcessStarter();
        _recentDocuments = recentDocuments;
        _logger = logger ?? NullLogger<ShellLauncher>.Instance;
    }

    /// <summary>
    /// 対象を開く。存在確認に成功した場合のみ起動する。
    /// </summary>
    /// <param name="targetPath">対象パス。</param>
    /// <param name="kind">対象の種別。</param>
    /// <param name="mode">開き方。</param>
    /// <param name="onLaunching">
    /// 存在確認を通り、シェルへ渡す直前に呼ぶ。**この先で待たされるのは
    /// 開く側のアプリの都合**（Excel がパスワードを尋ねている間は DDE の応答が返らない）なので、
    /// 呼び出し側はここからの待ちを「開けなかった」と区別できる。呼ぶのは起動を試みるスレッド。
    /// </param>
    public OperationResult Open(string targetPath, TargetKind kind, OpenMode mode, Action? onLaunching = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        // 親フォルダを開く場合は親ディレクトリの存在を見る。
        var (probePath, probeKind) = mode == OpenMode.ParentFolder
            ? (GetParentDirectory(targetPath), TargetKind.Folder)
            : (targetPath, kind);

        if (probePath.Length == 0)
        {
            return OperationResult.Failure(LaunchFailureReason.NotFound);
        }

        var existence = _probe.Check(probePath, probeKind);
        switch (existence)
        {
            case ExistenceResult.Missing:
                _logger.LogInformation("対象が見つかりません: {Path}", probePath);
                return OperationResult.Failure(LaunchFailureReason.NotFound);

            case ExistenceResult.Inaccessible:
                // タイムアウト、または共有フォルダへ届かなかった。**存在は判定できていない。**
                _logger.LogInformation("存在を確かめられませんでした: {Path}", probePath);
                return OperationResult.Failure(LaunchFailureReason.NetworkUnavailable);

            case ExistenceResult.AccessDenied:
                _logger.LogInformation("親をたどれませんでした: {Path}", probePath);
                return OperationResult.Failure(LaunchFailureReason.AccessDenied);
        }

        onLaunching?.Invoke();

        try
        {
            _processStarter.Start(mode == OpenMode.ParentFolder
                ? BuildExplorerStartInfo(targetPath)
                : BuildShellExecuteStartInfo(targetPath));

            RegisterRecentDocument(targetPath, mode);

            return OperationResult.Success();
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "アクセスが拒否されました: {Path}", targetPath);
            return OperationResult.Failure(LaunchFailureReason.AccessDenied, ex.Message);
        }
        catch (Win32Exception ex)
        {
            var reason = ClassifyWin32(ex);
            _logger.LogWarning(
                ex, "起動に失敗しました（NativeErrorCode={Code}）: {Path}", ex.NativeErrorCode, targetPath);

            return OperationResult.Failure(reason, ex.Message);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            _logger.LogWarning(ex, "起動に失敗しました: {Path}", targetPath);
            return OperationResult.Failure(LaunchFailureReason.LaunchFailed, ex.Message);
        }
    }

    /// <summary>
    /// 開いた対象を Windows の「最近使った項目」へ登録する。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **登録するのは「開く」（<see cref="OpenMode.DefaultApplication"/>）だけ。**
    /// <see cref="OpenMode.ParentFolder"/> は「置き場所を見る」操作で、開いたのは対象ではなく
    /// その親。親を履歴へ入れると、使っていないフォルダが一覧の先頭へ並ぶ。
    /// </para>
    /// <para>
    /// **失敗しても「開く」は成功のまま。**履歴に載らないのは不便だが、開けたことに変わりはない。
    /// ここで結果を差し替えると、利用者には「開いたのに失敗と出る」ように見える。
    /// </para>
    /// <para>
    /// 呼ぶのは起動に成功した後。先に呼ぶと、起動できなかった対象まで履歴へ入る。
    /// </para>
    /// </remarks>
    private void RegisterRecentDocument(string targetPath, OpenMode mode)
    {
        if (_recentDocuments is null || mode != OpenMode.DefaultApplication)
        {
            return;
        }

        if (!_recentDocuments.TryRegister(targetPath))
        {
            _logger.LogInformation("最近使った項目へ登録できませんでした: {Path}", targetPath);
        }
    }

    /// <summary>「開く」の結果から <c>link_state</c> の新しい値を決める。</summary>
    public static LinkState? ResolveLinkState(OperationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result switch
        {
            { Succeeded: true } => LinkState.Exists,
            { Reason: LaunchFailureReason.NotFound } => LinkState.Missing,

            // それ以外は存在の有無が判定できていないため更新しない。
            _ => null,
        };
    }

    /// <summary>既定アプリで開くための起動情報。</summary>
    internal static ProcessStartInfo BuildShellExecuteStartInfo(string targetPath) =>
        new(targetPath) { UseShellExecute = true };

    /// <summary>
    /// 親フォルダを開いて対象を選択するための起動情報。
    /// </summary>
    /// <remarks>
    /// <c>UseShellExecute = false</c> を指定し、<c>ArgumentList</c> ではなく <c>Arguments</c> へ
    /// <c>/select,"&lt;path&gt;"</c> の形で組み立てる（<c>/select,</c> の直後に空白を入れない）。
    /// <c>ArgumentList</c> はエスケープ規則が explorer.exe の期待と合わない。
    /// パスに <c>"</c> が含まれる場合は引数が壊れるため、<c>/select</c> を諦めて親フォルダを開く。
    /// </remarks>
    internal static ProcessStartInfo BuildExplorerStartInfo(string targetPath)
    {
        if (targetPath.Contains('"', StringComparison.Ordinal))
        {
            // フォールバック。対象の選択は諦め、親フォルダだけを開く。
            return new ProcessStartInfo(GetParentDirectory(targetPath)) { UseShellExecute = true };
        }

        return new ProcessStartInfo("explorer.exe")
        {
            UseShellExecute = false,
            Arguments = $"/select,\"{targetPath}\"",
        };
    }

    /// <summary>親ディレクトリを取り出す。末尾の区切りは無視する。</summary>
    internal static string GetParentDirectory(string targetPath)
    {
        var trimmed = targetPath.TrimEnd('\\', '/');
        var separator = trimmed.LastIndexOfAny(['\\', '/']);

        return separator <= 0 ? string.Empty : trimmed[..separator];
    }

    /// <summary>UNC パスか。到達不可の分類に使う。</summary>
    internal static bool IsUncPath(string path) =>
        path.Length >= 2 && path[0] is '\\' or '/' && path[1] is '\\' or '/';

    private static LaunchFailureReason ClassifyWin32(Win32Exception exception) =>
        exception.NativeErrorCode switch
        {
            // ERROR_NO_ASSOCIATION
            1155 => LaunchFailureReason.NoAssociation,

            // ERROR_ACCESS_DENIED
            5 => LaunchFailureReason.AccessDenied,

            // ERROR_BAD_NETPATH / ERROR_NETNAME_DELETED / ERROR_NETWORK_UNREACHABLE
            53 or 64 or 1231 => LaunchFailureReason.NetworkUnavailable,

            _ => LaunchFailureReason.LaunchFailed,
        };

    /// <summary>表示名を取り出す（一覧の表示と同じ規則）。</summary>
    internal static string GetDisplayName(string targetPath) => TextNormalizer.GetDisplayName(targetPath);
}
