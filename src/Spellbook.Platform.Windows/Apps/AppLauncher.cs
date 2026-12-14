using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Platform.Windows.Shell;

namespace Spellbook.Platform.Windows.Apps;

/// <summary>
/// アプリランチャーからアプリケーションを起動する（要件「アプリランチャー」）。
/// </summary>
/// <remarks>
/// <para>
/// **起動は解析名で行う。**実体のパスは持たない項目があるため、そちらは使えない。
/// <c>shell:AppsFolder\{解析名}</c> を <c>ShellExecute</c> に渡すと、
/// Win32 と Microsoft Store のどちらも同じ経路で起動できる。
/// </para>
/// <para>
/// **存在確認はしない。**Recent Files の「開く」は事前に存在を確かめてから起動するが、
/// アプリ一覧は AppFolder の写しで、確かめる対象のパスが無い項目がある。失敗したときに
/// 理由を返す形にする。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class AppLauncher
{
    private readonly IProcessStarter _processStarter;
    private readonly ILogger _logger;

    public AppLauncher(IProcessStarter? processStarter = null, ILogger<AppLauncher>? logger = null)
    {
        _processStarter = processStarter ?? new ProcessStarter();
        _logger = logger ?? NullLogger<AppLauncher>.Instance;
    }

    /// <summary>
    /// 解析名でアプリケーションを起動する。
    /// </summary>
    /// <param name="parsingName">AppFolder の解析名（原文）。</param>
    public OperationResult Launch(string parsingName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parsingName);

        try
        {
            _processStarter.Start(BuildStartInfo(parsingName));
            return OperationResult.Success();
        }
        catch (Win32Exception ex)
        {
            _logger.LogWarning(ex, "アプリを起動できませんでした: {ParsingName}", parsingName);

            // 関連付けなし（1155）だけは Recent Files 側と同じ分類にそろえる。
            var reason = ex.NativeErrorCode == 1155
                ? LaunchFailureReason.NoAssociation
                : LaunchFailureReason.LaunchFailed;

            return OperationResult.Failure(reason, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "アプリを起動できませんでした: {ParsingName}", parsingName);
            return OperationResult.Failure(LaunchFailureReason.LaunchFailed, ex.Message);
        }
    }

    /// <summary>
    /// <c>ShellExecute</c> へ渡す起動情報を組み立てる。
    /// </summary>
    /// <remarks>
    /// <c>UseShellExecute = true</c> が要る。<c>shell:AppsFolder\…</c> は実行ファイルのパスではなく
    /// Shell の名前空間の指定で、<c>CreateProcess</c> では解決できない。
    /// </remarks>
    internal static ProcessStartInfo BuildStartInfo(string parsingName) =>
        new($@"shell:AppsFolder\{parsingName}") { UseShellExecute = true };
}
