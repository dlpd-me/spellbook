using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spellbook.Platform.Windows.Interop;

namespace Spellbook.Platform.Windows.Icons;

/// <summary>
/// 層をまたいで渡すアイコン。
/// </summary>
/// <remarks>
/// <c>HICON</c> は渡さない。BGRA8 のピクセルバッファとして持つため、
/// 受け取った側にハンドルの解放責務が発生しない。<c>Spellbook.App</c> はここから
/// <c>WriteableBitmap</c> を作る。
/// </remarks>
/// <param name="Width">幅（ピクセル）。</param>
/// <param name="Height">高さ（ピクセル）。</param>
/// <param name="Bgra">BGRA8 のピクセル。長さは <c>Width * Height * 4</c>。</param>
public sealed record IconBitmap(int Width, int Height, byte[] Bgra);

/// <summary>
/// 拡張子・フォルダ既定のアイコンを取得してキャッシュする。
/// </summary>
/// <remarks>
/// <para>
/// <c>SHGFI_USEFILEATTRIBUTES</c> を指定するため、**実ファイルへ触れない**。
/// リンク切れのパスでもファイルシステムへアクセスしない。
/// </para>
/// <para>
/// キャッシュは拡張子 1 つにつき 1 エントリ、フォルダ既定で 1 エントリ。
/// パス単位では取得しない。上限を超えたら古いものから捨てる。
/// </para>
/// <para>
/// **<c>HICON</c> をこのクラスの外へ出さない。** 変換した直後に <c>DestroyIcon</c> を呼び、
/// 解放漏れの発生箇所を 1 か所に閉じ込める。
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class IconProvider
{
    /// <summary>キャッシュの上限。拡張子は理屈上いくらでも増えるため上限を設ける。</summary>
    public const int CacheCapacity = 512;

    /// <summary>フォルダ既定のキャッシュキー。拡張子と衝突しない形にする。</summary>
    private const string FolderKey = "<folder>";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<CacheEntry>> _cache =
        new(StringComparer.Ordinal);

    // 先頭が最近使ったもの。あふれたら末尾から捨てる（LRU）。
    private readonly LinkedList<CacheEntry> _order = new();
    private readonly ILogger _logger;

    public IconProvider(ILogger<IconProvider>? logger = null) =>
        _logger = logger ?? NullLogger<IconProvider>.Instance;

    private sealed record CacheEntry(string Key, IconBitmap? Bitmap);

    public int CachedCount
    {
        get
        {
            lock (_gate)
            {
                return _cache.Count;
            }
        }
    }

    /// <summary>拡張子（小文字・ドットなし）のアイコン。取得できなければ <c>null</c>。</summary>
    public IconBitmap? GetForExtension(string extension)
    {
        ArgumentNullException.ThrowIfNull(extension);

        var normalized = extension.TrimStart('.').ToLowerInvariant();
        return GetOrAdd(normalized, static key => Load($"dummy.{key}", isDirectory: false));
    }

    /// <summary>フォルダ既定のアイコン。</summary>
    public IconBitmap? GetForFolder() =>
        GetOrAdd(FolderKey, static _ => Load("dummy", isDirectory: true));

    /// <summary>アプリ一覧のアイコンのキャッシュキーの接頭辞。拡張子のキーと衝突させない。</summary>
    private const string AppKeyPrefix = "app:";

    /// <summary>
    /// アプリ一覧の項目のアイコン（要件「アプリランチャー」）。
    /// </summary>
    /// <param name="parsingName">AppFolder の解析名（原文）。</param>
    /// <remarks>
    /// <para>
    /// **拡張子からは取れない。**Microsoft Store のアプリは実体のパスを持たず、解析名も
    /// 拡張子を持たない。`shell:AppsFolder\{解析名}` をシェル名前空間の項目として解決し、
    /// そこからアイコンを取る。
    /// </para>
    /// <para>
    /// キャッシュは拡張子と共有するが、キーに接頭辞を付けて衝突させない。項目数は実測で
    /// 208 件なので、容量 512 に収まる。
    /// </para>
    /// </remarks>
    public IconBitmap? GetForApp(string parsingName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parsingName);

        return GetOrAdd(AppKeyPrefix + parsingName, static key =>
            LoadFromShellNamespace($@"shell:AppsFolder\{key[AppKeyPrefix.Length..]}"));
    }

    /// <summary>
    /// シェル名前空間の項目からアイコンを取る。
    /// </summary>
    /// <remarks>
    /// <c>SHParseDisplayName</c> が返す PIDL は <c>CoTaskMemFree</c> で解放する。
    /// <c>HICON</c> は変換の直後に <c>DestroyIcon</c> する。
    /// どちらも取り残すと、208 件の走査を繰り返すたびに積み上がる。
    /// </remarks>
    private static IconBitmap? LoadFromShellNamespace(string parsingPath)
    {
        var hr = IconNativeMethods.SHParseDisplayName(
            parsingPath, IntPtr.Zero, out var pidl, 0, out _);

        if (hr != 0 || pidl == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var info = default(IconNativeMethods.SHFILEINFOW);

            var result = IconNativeMethods.SHGetFileInfoPidl(
                pidl,
                0,
                ref info,
                (uint)System.Runtime.InteropServices.Marshal.SizeOf<IconNativeMethods.SHFILEINFOW>(),
                IconNativeMethods.SHGFI_PIDL
                | IconNativeMethods.SHGFI_ICON
                | IconNativeMethods.SHGFI_LARGEICON);

            if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                return ConvertToBgra(info.hIcon);
            }
            finally
            {
                IconNativeMethods.DestroyIcon(info.hIcon);
            }
        }
        finally
        {
            IconNativeMethods.CoTaskMemFree(pidl);
        }
    }

    /// <summary>キャッシュを空にする。プロセス終了時に呼ぶ。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _cache.Clear();
            _order.Clear();
        }
    }

    private IconBitmap? GetOrAdd(string key, Func<string, IconBitmap?> factory)
    {
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var existing))
            {
                _order.Remove(existing);
                _order.AddFirst(existing);
                return existing.Value.Bitmap;
            }
        }

        // 取得は錠の外で行う。SHGetFileInfo は時間がかかることがある。
        IconBitmap? bitmap;
        try
        {
            bitmap = factory(key);
        }
        catch (Exception ex) when (ex is not (EntryPointNotFoundException or DllNotFoundException))
        {
            // 取得失敗は致命的ではない。呼び出し側はプレースホルダを表示する。
            // ただし P/Invoke の宣言誤りは実行環境の問題ではなく不具合なので、握りつぶさず投げ直す。
            _logger.LogDebug(ex, "アイコンを取得できませんでした: {Key}", key);
            bitmap = null;
        }

        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var raced))
            {
                return raced.Value.Bitmap;
            }

            var node = _order.AddFirst(new CacheEntry(key, bitmap));
            _cache[key] = node;

            while (_cache.Count > CacheCapacity && _order.Last is { } last)
            {
                _cache.Remove(last.Value.Key);
                _order.RemoveLast();
            }

            return bitmap;
        }
    }

    /// <summary>
    /// <c>SHGetFileInfo</c> でアイコンを取り、BGRA8 へ変換して即座に <c>HICON</c> を解放する。
    /// </summary>
    private static IconBitmap? Load(string pseudoPath, bool isDirectory)
    {
        var info = default(IconNativeMethods.SHFILEINFOW);
        var attributes = isDirectory
            ? IconNativeMethods.FILE_ATTRIBUTE_DIRECTORY
            : IconNativeMethods.FILE_ATTRIBUTE_NORMAL;

        var result = IconNativeMethods.SHGetFileInfo(
            pseudoPath,
            attributes,
            ref info,
            (uint)System.Runtime.InteropServices.Marshal.SizeOf<IconNativeMethods.SHFILEINFOW>(),
            IconNativeMethods.SHGFI_ICON
            | IconNativeMethods.SHGFI_LARGEICON
            | IconNativeMethods.SHGFI_USEFILEATTRIBUTES);

        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return ConvertToBgra(info.hIcon);
        }
        finally
        {
            // 変換した直後に必ず解放する。try/finally にしているのは、
            // 変換で例外が出てもハンドルを取り残さないため。
            IconNativeMethods.DestroyIcon(info.hIcon);
        }
    }

    /// <summary><c>HICON</c> を BGRA8 のピクセルバッファへ変換する。</summary>
    private static IconBitmap? ConvertToBgra(IntPtr icon)
    {
        if (!IconNativeMethods.GetIconInfo(icon, out var iconInfo))
        {
            return null;
        }

        try
        {
            if (iconInfo.hbmColor == IntPtr.Zero)
            {
                // モノクロアイコン。マスクだけを持つ形式は初期版では扱わない。
                return null;
            }

            var bitmap = default(IconNativeMethods.BITMAP);
            if (IconNativeMethods.GetObject(
                    iconInfo.hbmColor,
                    System.Runtime.InteropServices.Marshal.SizeOf<IconNativeMethods.BITMAP>(),
                    ref bitmap) == 0)
            {
                return null;
            }

            var width = bitmap.bmWidth;
            var height = bitmap.bmHeight;
            if (width <= 0 || height <= 0)
            {
                return null;
            }

            var header = new IconNativeMethods.BITMAPINFOHEADER
            {
                biSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<IconNativeMethods.BITMAPINFOHEADER>(),
                biWidth = width,

                // 負の高さでトップダウン（先頭行が上端）にする。
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = IconNativeMethods.BI_RGB,
            };

            var pixels = new byte[width * height * 4];
            var screenDc = IconNativeMethods.GetDC(IntPtr.Zero);
            try
            {
                var copied = IconNativeMethods.GetDIBits(
                    screenDc, iconInfo.hbmColor, 0, (uint)height, pixels, ref header, IconNativeMethods.DIB_RGB_COLORS);

                if (copied == 0)
                {
                    return null;
                }
            }
            finally
            {
                IconNativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            }

            return new IconBitmap(width, height, pixels);
        }
        finally
        {
            // GetIconInfo が作ったビットマップは呼び出し側が解放する。
            if (iconInfo.hbmColor != IntPtr.Zero)
            {
                IconNativeMethods.DeleteObject(iconInfo.hbmColor);
            }

            if (iconInfo.hbmMask != IntPtr.Zero)
            {
                IconNativeMethods.DeleteObject(iconInfo.hbmMask);
            }
        }
    }
}
