using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Core.Domain;

namespace Spellbook.Platform.Windows.Apps;

/// <summary>
/// Shell の <c>shell:AppsFolder</c> を列挙する実装（要件「アプリランチャー」）。
/// </summary>
/// <remarks>
/// <para>
/// 項目の識別子は <c>FolderItem.Path</c>（解析名）。実測では Win32 なら実体パス、
/// Microsoft Store のアプリなら AppUserModelID が返る。
/// </para>
/// <para>
/// **COM を使うので STA でなくてもよいが、必ず解放する。**`Marshal.ReleaseComObject` を
/// 呼ばずに放置すると、208 件規模の列挙を繰り返したときにハンドルが積み上がる。
/// </para>
/// <para>
/// アプリ以外の項目（ドキュメントの `.chm`、リンクの `.url`、フォルダ）も含まれる。
/// Windows の「すべてのアプリ」と同じ内容で、絞り込む規則を持ち込まない（要件は AppFolder の写し）。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class ShellAppFolderScanner : IAppFolderScanner
{
    /// <summary>AppFolder の既知フォルダ ID。</summary>
    private const string AppsFolderPath = "shell:AppsFolder";

    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    public ShellAppFolderScanner(
        TimeProvider? timeProvider = null,
        ILogger<ShellAppFolderScanner>? logger = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<ShellAppFolderScanner>.Instance;
    }

    public Task<AppScanResult> ScanAsync(
        IProgress<(int Scanned, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Scan(progress, cancellationToken), cancellationToken);
    }

    private AppScanResult Scan(
        IProgress<(int Scanned, int Total)>? progress,
        CancellationToken cancellationToken)
    {
        object? shell = null;
        object? folder = null;
        object? items = null;

        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application")
                ?? throw new InvalidOperationException("Shell.Application を解決できません。");

            shell = Activator.CreateInstance(shellType)
                ?? throw new InvalidOperationException("Shell.Application を生成できません。");

            folder = Invoke(shell, "NameSpace", AppsFolderPath)
                ?? throw new InvalidOperationException("shell:AppsFolder を開けません。");

            items = Invoke(folder, "Items")
                ?? throw new InvalidOperationException("AppsFolder の項目を取得できません。");

            var total = Convert.ToInt32(
                GetProperty(items, "Count") ?? 0, System.Globalization.CultureInfo.InvariantCulture);

            progress?.Report((0, total));

            var syncedAt = _timeProvider.GetLocalNow();
            var entries = new List<AppEntry>(total);

            // 同じ解析名が 2 回現れることは無いはずだが、あっても DB の一意制約で落とさない。
            var seen = new HashSet<string>(StringComparer.Ordinal);

            for (var i = 0; i < total; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                object? item = null;
                try
                {
                    item = Invoke(items, "Item", i);
                    if (item is null)
                    {
                        continue;
                    }

                    var parsingName = GetProperty(item, "Path") as string;
                    var displayName = GetProperty(item, "Name") as string;

                    if (string.IsNullOrWhiteSpace(parsingName) || string.IsNullOrWhiteSpace(displayName))
                    {
                        continue;
                    }

                    var (targetPath, exeName) = ResolveTarget(item, parsingName);

                    var entry = AppEntry.Create(
                        parsingName, displayName, targetPath, syncedAt, exeName: exeName);
                    if (seen.Add(entry.ParsingKey))
                    {
                        entries.Add(entry);
                    }
                }
                finally
                {
                    Release(item);
                }

                if ((i + 1) % 16 == 0 || i + 1 == total)
                {
                    progress?.Report((i + 1, total));
                }
            }

            _logger.LogInformation("AppFolder を走査しました: {Count} 件", entries.Count);
            return AppScanResult.Success(entries);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 例外は投げ返さず結果で返す。呼び出し側は DB を触らずに前回の内容を残す。
            _logger.LogError(ex, "AppFolder の走査に失敗しました。");
            return AppScanResult.Failure(ex.Message);
        }
        finally
        {
            Release(items);
            Release(folder);
            Release(shell);
        }
    }

    /// <summary>
    /// 実体のパスと実行ファイル名を決める。
    /// </summary>
    /// <returns>実体のパス（取れなければ空文字）と、実行ファイル名（同）。</returns>
    /// <remarks>
    /// <para>
    /// 情報源は 2 つ。Win32 は <c>System.Link.TargetParsingPath</c>、Microsoft Store の
    /// アプリはパッケージの <c>AppxManifest.xml</c> の <c>Executable</c>。
    /// 実測（203 件）で 197 件から実行ファイル名を取れた。
    /// </para>
    /// <para>
    /// **AUMID は使わない**。`Microsoft.WindowsNotepad_…` を検索対象にすると
    /// 「WindowsNotepad」や「windows」でも当たり、スタートメニューの挙動と食い違う。
    /// </para>
    /// <para>
    /// **ここでも実在は確かめない**（要件）。組み立てたパスをそのまま持つ。
    /// </para>
    /// </remarks>
    private (string TargetPath, string ExeName) ResolveTarget(object item, string parsingName)
    {
        // 1) Win32。リンク先のパス。
        if (GetExtendedProperty(item, "System.Link.TargetParsingPath") is { Length: > 0 } linkTarget
            && LooksLikePath(linkTarget))
        {
            return (linkTarget, linkTarget);
        }

        // 2) Microsoft Store。パッケージの導入先とマニフェストの Executable を組み立てる。
        if (GetExtendedProperty(item, "System.AppUserModel.PackageInstallPath") is { Length: > 0 } packageRoot
            && ReadPackageExecutable(packageRoot) is { Length: > 0 } relative)
        {
            var full = Path.Combine(packageRoot, relative.Replace('/', '\\'));
            return (full, full);
        }

        // 3) どちらも取れないときは、解析名がパスの形ならそれを使う。
        return LooksLikePath(parsingName) ? (parsingName, parsingName) : (string.Empty, string.Empty);
    }

    /// <summary>
    /// パッケージのマニフェストから最初の <c>Executable</c> を読む。
    /// </summary>
    /// <remarks>
    /// <c>C:\Program Files\WindowsApps</c> は ACL で守られているが、
    /// <c>AppxManifest.xml</c> 自体は読める（実測で 47 件すべて成功）。
    /// 読めなくても走査は止めない。別名が 1 件取れないだけ。
    /// </remarks>
    private string? ReadPackageExecutable(string packageRoot)
    {
        try
        {
            var manifest = Path.Combine(packageRoot, "AppxManifest.xml");
            var document = System.Xml.Linq.XDocument.Load(manifest);

            if (document.Root is not { } root)
            {
                return null;
            }

            var ns = root.GetDefaultNamespace();
            foreach (var application in document.Descendants(ns + "Application"))
            {
                if (application.Attribute("Executable")?.Value is { Length: > 0 } executable)
                {
                    return executable;
                }
            }

            return null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "パッケージのマニフェストを読めませんでした: {Root}", packageRoot);
            return null;
        }
    }

    /// <summary>拡張プロパティを読む。取れなければ <c>null</c>。</summary>
    private static string? GetExtendedProperty(object item, string name)
    {
        try
        {
            return Invoke(item, "ExtendedProperty", name) as string;
        }
        catch
        {
            // 項目によっては持たない。呼び出し自体が失敗することもある。
            return null;
        }
    }

    /// <summary>
    /// 解析名がパスの形か。
    /// </summary>
    /// <remarks>
    /// ドライブ文字（<c>C:\</c>）か UNC（<c>\\</c>）で始まるものをパスとみなす。
    /// AppUserModelID は <c>Microsoft.WindowsCalculator_8wekyb3d8bbwe!App</c> の形で、
    /// どちらの接頭辞も持たない。**実在するかは確かめない。**
    /// </remarks>
    internal static bool LooksLikePath(string parsingName)
    {
        if (parsingName.Length >= 2 && parsingName[0] == '\\' && parsingName[1] == '\\')
        {
            return true;
        }

        return parsingName.Length >= 3
            && char.IsAsciiLetter(parsingName[0])
            && parsingName[1] == ':'
            && parsingName[2] is '\\' or '/';
    }

    private static object? Invoke(object target, string name, params object?[] args) =>
        target.GetType().InvokeMember(
            name,
            System.Reflection.BindingFlags.InvokeMethod,
            binder: null,
            target,
            args);

    private static object? GetProperty(object target, string name) =>
        target.GetType().InvokeMember(
            name,
            System.Reflection.BindingFlags.GetProperty,
            binder: null,
            target,
            args: null);

    private static void Release(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            Marshal.ReleaseComObject(comObject);
        }
    }
}
