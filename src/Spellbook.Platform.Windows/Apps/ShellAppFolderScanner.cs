using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Core.Domain;
using Spellbook.Platform.Windows.Interop;

namespace Spellbook.Platform.Windows.Apps;

/// <summary>
/// Shell の <c>shell:AppsFolder</c> を列挙する実装（要件「アプリランチャー」）。
/// </summary>
/// <remarks>
/// <para>
/// 項目の識別子は解析名（<c>SIGDN_DESKTOPABSOLUTEPARSING</c>。<c>Shell.Application</c> の
/// <c>FolderItem.Path</c> と同じ値）。実測では Win32 なら実体パス、Microsoft Store のアプリなら
/// AppUserModelID が返る。
/// </para>
/// <para>
/// **COM を使うので STA でなくてもよいが、必ず解放する。**ラッパーを解放せずに放置すると、
/// 208 件規模の列挙を繰り返したときにハンドルが積み上がる。
/// </para>
/// <para>
/// **COM はソース生成のインターフェイス（<c>IShellItem2</c>・<c>IEnumShellItems</c>）で呼ぶ。**
/// <c>Shell.Application</c> を IDispatch の遅延呼び出しで叩く形は、トリミングと Native AOT では
/// 組み込みの COM が無効になるため動かない。
/// </para>
/// <para>
/// アプリ以外の項目（ドキュメントの `.chm`、リンクの `.url`、フォルダ）も含まれる。
/// Windows の「すべてのアプリ」と同じ内容で、絞り込む規則を持ち込まない（要件は AppFolder の写し）。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class ShellAppFolderScanner : IAppFolderScanner
{
    /// <summary>ソース生成の COM ラッパー。Native AOT でも動く。</summary>
    private static readonly StrategyBasedComWrappers ComWrappers = new();

    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly Func<IEnumShellItems> _openEnumerator;

    public ShellAppFolderScanner(
        TimeProvider? timeProvider = null,
        ILogger<ShellAppFolderScanner>? logger = null)
        : this(OpenAppsFolder, timeProvider, logger)
    {
    }

    /// <summary>列挙の途中の失敗を起こすテストのために、列挙子を差し替えられるようにする。</summary>
    internal ShellAppFolderScanner(
        Func<IEnumShellItems> openEnumerator,
        TimeProvider? timeProvider = null,
        ILogger<ShellAppFolderScanner>? logger = null)
    {
        _openEnumerator = openEnumerator;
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
        IEnumShellItems? enumerator = null;
        var children = new List<IShellItem2>();

        try
        {
            enumerator = _openEnumerator();

            // 進捗の分母が要るので、先に項目を集めてから読む。集めるだけなら速い。
            CollectItems(enumerator, children, Wrap<IShellItem2>, cancellationToken);

            var total = children.Count;
            progress?.Report((0, total));

            var syncedAt = _timeProvider.GetLocalNow();
            var entries = new List<AppEntry>(total);

            // 同じ解析名が 2 回現れることは無いはずだが、あっても DB の一意制約で落とさない。
            var seen = new HashSet<string>(StringComparer.Ordinal);

            for (var i = 0; i < total; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var item = children[i];
                var parsingName = GetDisplayName(item, ShellItemNativeMethods.SigdnDesktopAbsoluteParsing);
                var displayName = GetDisplayName(item, ShellItemNativeMethods.SigdnNormalDisplay);

                if (!string.IsNullOrWhiteSpace(parsingName) && !string.IsNullOrWhiteSpace(displayName))
                {
                    var (targetPath, exeName) = ResolveTarget(item, parsingName);

                    var entry = AppEntry.Create(
                        parsingName, displayName, targetPath, syncedAt, exeName: exeName);
                    if (seen.Add(entry.ParsingKey))
                    {
                        entries.Add(entry);
                    }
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
            foreach (var child in children)
            {
                Release(child);
            }

            Release(enumerator);
        }
    }

    /// <summary><c>shell:AppsFolder</c> の列挙子を開く。</summary>
    internal static IEnumShellItems OpenAppsFolder()
    {
        ThrowIfFailed(
            ShellItemNativeMethods.SHGetKnownFolderItem(
                ShellItemNativeMethods.FolderIdAppsFolder, 0, 0, ShellItemNativeMethods.IidShellItem, out var folderPointer),
            "shell:AppsFolder を開けません。");
        var folder = Wrap<IShellItem>(folderPointer);

        try
        {
            ThrowIfFailed(
                folder.BindToHandler(
                    0, ShellItemNativeMethods.BhidEnumItems, ShellItemNativeMethods.IidEnumShellItems, out var enumPointer),
                "AppsFolder の項目を取得できません。");
            return Wrap<IEnumShellItems>(enumPointer);
        }
        finally
        {
            Release(folder);
        }
    }

    /// <summary>
    /// 列挙子の項目を最後まで集める。
    /// </summary>
    /// <param name="enumerator">列挙子。</param>
    /// <param name="items">集めた項目の追加先。途中で例外になっても、呼び出し側が解放できるように外から渡す。</param>
    /// <param name="wrap">受け取ったポインタを包む。**ポインタの参照はこの関数が引き取る。**</param>
    /// <param name="cancellationToken">キャンセル。</param>
    /// <remarks>
    /// <para>
    /// **正常な終わりは <c>S_FALSE</c> だけ。**失敗の HRESULT を終わりとみなすと、途中までの一覧で
    /// 同期して、生きているアプリを消してしまう。
    /// </para>
    /// <para>
    /// キャンセルは <c>Next</c> の前に見る。後で見ると、受け取ったポインタを解放する者がいなくなる。
    /// </para>
    /// </remarks>
    internal static void CollectItems<T>(
        IEnumShellItems enumerator,
        ICollection<T> items,
        Func<nint, T> wrap,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var hresult = enumerator.Next(1, out var pointer, out var fetched);
            if (hresult == ShellItemNativeMethods.S_FALSE)
            {
                return;
            }

            ThrowIfFailed(hresult, "AppsFolder の列挙が途中で失敗しました。");
            if (hresult != ShellItemNativeMethods.S_OK || fetched != 1 || pointer == 0)
            {
                throw new InvalidOperationException(
                    $"AppsFolder の列挙が想定外の結果を返しました（HRESULT=0x{hresult:X8}, fetched={fetched}）。");
            }

            items.Add(wrap(pointer));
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
    private (string TargetPath, string ExeName) ResolveTarget(IShellItem2 item, string parsingName)
    {
        // 1) Win32。リンク先のパス。
        if (GetExtendedProperty(item, ShellItemNativeMethods.LinkTargetParsingPath) is { Length: > 0 } linkTarget
            && LooksLikePath(linkTarget))
        {
            return (linkTarget, linkTarget);
        }

        // 2) Microsoft Store。パッケージの導入先とマニフェストの Executable を組み立てる。
        if (GetExtendedProperty(item, ShellItemNativeMethods.PackageInstallPath) is { Length: > 0 } packageRoot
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
    /// <remarks>項目によっては持たない。そのときは失敗の HRESULT が返る。</remarks>
    private static string? GetExtendedProperty(IShellItem2 item, in ShellItemNativeMethods.PropertyKey key) =>
        item.GetString(key, out var value) == ShellItemNativeMethods.S_OK ? TakeString(value) : null;

    /// <summary>項目の名前を読む。</summary>
    /// <remarks>どの項目も持つはずの値なので、読めなければ走査ごと失敗にする。飛ばすと一覧から消える。</remarks>
    private static string? GetDisplayName(IShellItem item, int sigdn)
    {
        ThrowIfFailed(item.GetDisplayName(sigdn, out var value), "AppsFolder の項目の名前を取得できません。");
        return TakeString(value);
    }

    /// <summary>Shell が <c>CoTaskMemAlloc</c> で返した文字列を読み、解放する。</summary>
    private static string? TakeString(nint value)
    {
        if (value == 0)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(value);
        }
        finally
        {
            Marshal.FreeCoTaskMem(value);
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

    private static void ThrowIfFailed(int hresult, string message)
    {
        if (hresult < 0)
        {
            throw new InvalidOperationException(message, Marshal.GetExceptionForHR(hresult));
        }
    }

    /// <summary>
    /// Shell から受け取ったポインタを、ソース生成の COM ラッパーで包む。
    /// </summary>
    /// <remarks>
    /// 包んだ時点でラッパーが参照を 1 つ持つので、受け取った参照はここで手放す。
    /// <c>UniqueInstance</c> にして、<see cref="Release"/> で確実に解放できるようにする。
    /// </remarks>
    private static T Wrap<T>(nint pointer)
    {
        try
        {
            return (T)ComWrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    private static void Release(object? comObject)
    {
        if (comObject is ComObject wrapper)
        {
            wrapper.FinalRelease();
        }
    }
}
