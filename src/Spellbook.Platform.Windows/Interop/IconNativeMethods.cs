using System.Runtime.InteropServices;

namespace Spellbook.Platform.Windows.Interop;

/// <summary>アイコン取得に使う Win32 API。</summary>
internal static partial class IconNativeMethods
{
    /// <summary>実ファイルへ触れず、渡した属性と拡張子だけでアイコンを決める。</summary>
    internal const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;

    internal const uint SHGFI_ICON = 0x000000100;
    internal const uint SHGFI_LARGEICON = 0x000000000;
    internal const uint SHGFI_SMALLICON = 0x000000001;

    /// <summary>第 1 引数を PIDL として扱う。シェル名前空間の項目に使う（アプリ一覧）。</summary>
    internal const uint SHGFI_PIDL = 0x000000008;

    internal const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
    internal const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;

    internal const int BI_RGB = 0;
    internal const uint DIB_RGB_COLORS = 0;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct SHFILEINFOW
    {
        internal IntPtr hIcon;
        internal int iIcon;
        internal uint dwAttributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        internal string szDisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        internal string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ICONINFO
    {
        // Win32 の BOOL は 4 バイト整数。bool + MarshalAs にすると構造体が blittable でなくなり、
        // LibraryImport のソース生成が扱えない（SYSLIB1051）。
        internal int fIcon;

        internal int xHotspot;
        internal int yHotspot;
        internal IntPtr hbmMask;
        internal IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAP
    {
        internal int bmType;
        internal int bmWidth;
        internal int bmHeight;
        internal int bmWidthBytes;
        internal ushort bmPlanes;
        internal ushort bmBitsPixel;
        internal IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BITMAPINFOHEADER
    {
        internal uint biSize;
        internal int biWidth;
        internal int biHeight;
        internal ushort biPlanes;
        internal ushort biBitCount;
        internal uint biCompression;
        internal uint biSizeImage;
        internal int biXPelsPerMeter;
        internal int biYPelsPerMeter;
        internal uint biClrUsed;
        internal uint biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    internal static extern IntPtr SHGetFileInfo(
        string pszPath,
        uint dwFileAttributes,
        ref SHFILEINFOW psfi,
        uint cbFileInfo,
        uint uFlags);

    /// <summary>
    /// PIDL 版。<c>shell:AppsFolder…</c> のようなシェル名前空間の項目からアイコンを取る。
    /// </summary>
    /// <remarks>
    /// パス版（<c>SHGFI_USEFILEATTRIBUTES</c>）では解決できない。Microsoft Store のアプリは
    /// 実体のパスを持たず、解析名も拡張子を持たないため。
    /// </remarks>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    internal static extern IntPtr SHGetFileInfoPidl(
        IntPtr pidl,
        uint dwFileAttributes,
        ref SHFILEINFOW psfi,
        uint cbFileInfo,
        uint uFlags);

    /// <summary>表示名から PIDL を作る。**解放は CoTaskMemFree。**</summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern int SHParseDisplayName(
        string pszName,
        IntPtr pbc,
        out IntPtr ppidl,
        uint sfgaoIn,
        out uint psfgaoOut);

    [DllImport("ole32.dll")]
    internal static extern void CoTaskMemFree(IntPtr pv);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyIcon(IntPtr hIcon);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DeleteObject(IntPtr hObject);

    // LibraryImport は DllImport と違い W / A の自動付与をしない。実体名を明示する。
    [LibraryImport("gdi32.dll", EntryPoint = "GetObjectW", SetLastError = true)]
    internal static partial int GetObject(IntPtr hgdiobj, int cbBuffer, ref BITMAP lpvObject);

    [LibraryImport("user32.dll")]
    internal static partial IntPtr GetDC(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    internal static partial int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [LibraryImport("gdi32.dll", SetLastError = true)]
    internal static partial int GetDIBits(
        IntPtr hdc,
        IntPtr hbm,
        uint start,
        uint cLines,
        byte[]? lpvBits,
        ref BITMAPINFOHEADER lpbmi,
        uint usage);
}
