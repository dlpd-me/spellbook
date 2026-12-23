using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Spellbook.Platform.Windows.Interop;

/// <summary>
/// Shell の項目（<c>IShellItem</c>）の宣言。アプリ一覧の走査（<c>shell:AppsFolder</c>）に使う。
/// </summary>
/// <remarks>
/// <para>
/// **COM はソース生成（<c>GeneratedComInterface</c>）で呼ぶ。**<c>Shell.Application</c> を
/// <c>Type.InvokeMember</c>（IDispatch の遅延呼び出し）で叩く形は、トリミングと Native AOT では
/// 組み込みの COM が無効になるため動かない。
/// </para>
/// <para>
/// 文字列は <c>CoTaskMemAlloc</c> で返るので、<c>nint</c> で受けて呼び出し側で解放する。
/// </para>
/// </remarks>
internal static partial class ShellItemNativeMethods
{
    /// <summary><c>FOLDERID_AppsFolder</c>。エクスプローラーの <c>shell:AppsFolder</c>。</summary>
    internal static readonly Guid FolderIdAppsFolder = new("1e87508d-89c2-42f0-8a7e-645a0f50ca58");

    /// <summary><c>BHID_EnumItems</c>。フォルダの子を <c>IEnumShellItems</c> で列挙する。</summary>
    internal static readonly Guid BhidEnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");

    internal static readonly Guid IidShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    internal static readonly Guid IidEnumShellItems = new("70629033-e363-4a28-a567-0db78006e6d7");

    /// <summary><c>System.Link.TargetParsingPath</c>。</summary>
    internal static readonly PropertyKey LinkTargetParsingPath =
        new(new Guid("b9b4b3fc-2b51-4a42-b5d8-324146afcf25"), 2);

    /// <summary><c>System.AppUserModel.PackageInstallPath</c>。</summary>
    internal static readonly PropertyKey PackageInstallPath =
        new(new Guid("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3"), 15);

    internal const int S_OK = 0;

    /// <summary>列挙の終わり。</summary>
    internal const int S_FALSE = 1;

    /// <summary><c>SIGDN_NORMALDISPLAY</c>。</summary>
    internal const int SigdnNormalDisplay = 0;

    /// <summary><c>SIGDN_PARENTRELATIVEPARSING</c>。</summary>
    internal const int SigdnParentRelativeParsing = unchecked((int)0x80018001);

    /// <summary><c>SIGDN_DESKTOPABSOLUTEPARSING</c>。</summary>
    internal const int SigdnDesktopAbsoluteParsing = unchecked((int)0x80028000);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct PropertyKey(Guid formatId, uint propertyId)
    {
        public readonly Guid FormatId = formatId;
        public readonly uint PropertyId = propertyId;
    }

    [LibraryImport("shell32.dll")]
    internal static partial int SHGetKnownFolderItem(
        in Guid rfid, uint flags, nint token, in Guid riid, out nint ppv);
}

/// <summary><c>IShellItem</c>。メソッドの並びは vtable の順。変えない。</summary>
[GeneratedComInterface]
[Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
internal partial interface IShellItem
{
    [PreserveSig]
    int BindToHandler(nint bindContext, in Guid handler, in Guid riid, out nint ppv);

    [PreserveSig]
    int GetParent(out nint parent);

    [PreserveSig]
    int GetDisplayName(int sigdnName, out nint name);

    [PreserveSig]
    int GetAttributes(uint mask, out uint attributes);

    [PreserveSig]
    int Compare(nint other, uint hint, out int order);
}

/// <summary><c>IShellItem2</c>。<c>GetString</c> までを宣言する（後ろのメソッドは使わない）。</summary>
[GeneratedComInterface]
[Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93")]
internal partial interface IShellItem2 : IShellItem
{
    [PreserveSig]
    int GetPropertyStore(int flags, in Guid riid, out nint ppv);

    [PreserveSig]
    int GetPropertyStoreWithCreateObject(int flags, nint createObject, in Guid riid, out nint ppv);

    [PreserveSig]
    int GetPropertyStoreForKeys(nint keys, uint count, int flags, in Guid riid, out nint ppv);

    [PreserveSig]
    int GetPropertyDescriptionList(in ShellItemNativeMethods.PropertyKey keyType, in Guid riid, out nint ppv);

    [PreserveSig]
    int Update(nint bindContext);

    [PreserveSig]
    int GetProperty(in ShellItemNativeMethods.PropertyKey key, nint propVariant);

    [PreserveSig]
    int GetCLSID(in ShellItemNativeMethods.PropertyKey key, out Guid clsid);

    [PreserveSig]
    int GetFileTime(in ShellItemNativeMethods.PropertyKey key, out long fileTime);

    [PreserveSig]
    int GetInt32(in ShellItemNativeMethods.PropertyKey key, out int value);

    [PreserveSig]
    int GetString(in ShellItemNativeMethods.PropertyKey key, out nint value);
}

/// <summary><c>IEnumShellItems</c>。</summary>
[GeneratedComInterface]
[Guid("70629033-e363-4a28-a567-0db78006e6d7")]
internal partial interface IEnumShellItems
{
    [PreserveSig]
    int Next(uint count, out nint item, out uint fetched);

    [PreserveSig]
    int Skip(uint count);

    [PreserveSig]
    int Reset();

    [PreserveSig]
    int Clone(out nint enumerator);
}
