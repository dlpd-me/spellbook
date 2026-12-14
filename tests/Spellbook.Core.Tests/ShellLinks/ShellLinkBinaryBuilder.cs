using System.Buffers.Binary;
using System.Text;

namespace Spellbook.Core.Tests.ShellLinks;

/// <summary>
/// テスト用の <c>.lnk</c> バイト列を組み立てる。
/// </summary>
/// <remarks>
/// <para>
/// 実環境の Recent フォルダに依存せず、同じ入力から同じバイト列が得られるようにする。
/// 各フィールドの意味は <c>tests/data/shortcuts/README.md</c> を参照。
/// </para>
/// <para>
/// 構造は MS-SHLLINK に従う。
/// <c>ShellLinkHeader</c>(76) → [<c>LinkTargetIDList</c>] → [<c>LinkInfo</c>] → [<c>StringData</c> …]。
/// </para>
/// </remarks>
internal sealed class ShellLinkBinaryBuilder
{
    // LinkFlags（MS-SHLLINK 2.1.1）
    internal const uint HasLinkTargetIDList = 0x00000001;
    internal const uint HasLinkInfo = 0x00000002;
    internal const uint HasName = 0x00000004;
    internal const uint HasRelativePath = 0x00000008;
    internal const uint HasWorkingDir = 0x00000010;
    internal const uint HasArguments = 0x00000020;
    internal const uint HasIconLocation = 0x00000040;
    internal const uint IsUnicode = 0x00000080;

    internal const uint FileAttributeNormal = 0x00000080;
    internal const uint FileAttributeDirectory = 0x00000010;

    private static readonly byte[] Clsid =
    [
        0x01, 0x14, 0x02, 0x00,
        0x00, 0x00,
        0x00, 0x00,
        0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46,
    ];

    /// <summary>対象がフォルダかどうか。<c>FileAttributes</c> に反映する。</summary>
    public bool IsDirectory { get; set; }

    /// <summary>ヘッダの <c>CreationTime</c>（FILETIME 生値）。0 は「値なし」。</summary>
    public ulong CreationTime { get; set; }

    public ulong AccessTime { get; set; }

    public ulong WriteTime { get; set; }

    public ushort HotKey { get; set; }

    public int IconIndex { get; set; }

    /// <summary>文字列を UTF-16LE で書くか。<c>false</c> なら <see cref="AnsiEncoding"/> を使う。</summary>
    public bool Unicode { get; set; } = true;

    public Encoding AnsiEncoding { get; set; } = Encoding.Latin1;

    /// <summary><c>LinkTargetIDList</c> を挟むか。中身は読み飛ばされるためダミーで足りる。</summary>
    public int TargetIdListSize { get; set; }

    /// <summary><c>LinkInfo.LocalBasePath</c>。ローカルパスの基底。</summary>
    public string? LocalBasePath { get; set; }

    /// <summary><c>CommonNetworkRelativeLink.NetName</c>。UNC パスの基底。</summary>
    public string? NetName { get; set; }

    /// <summary><c>LinkInfo.CommonPathSuffix</c>。</summary>
    public string CommonPathSuffix { get; set; } = string.Empty;

    /// <summary><c>LinkInfo</c> に Unicode 版オフセットを含めるか（<c>LinkInfoHeaderSize</c> ≧ 0x24）。</summary>
    public bool LinkInfoUnicodeOffsets { get; set; } = true;

    public string? Name { get; set; }

    public string? RelativePath { get; set; }

    public string? WorkingDirectory { get; set; }

    public string? Arguments { get; set; }

    public string? IconLocation { get; set; }

    /// <summary>ヘッダの <c>HeaderSize</c> を壊す。シグネチャ不正のテスト用。</summary>
    public uint? OverrideHeaderSize { get; set; }

    /// <summary>CLSID を壊す。シグネチャ不正のテスト用。</summary>
    public bool CorruptClsid { get; set; }

    public byte[] Build()
    {
        var flags = 0u;
        if (TargetIdListSize > 0)
        {
            flags |= HasLinkTargetIDList;
        }

        if (LocalBasePath is not null || NetName is not null)
        {
            flags |= HasLinkInfo;
        }

        if (Name is not null)
        {
            flags |= HasName;
        }

        if (RelativePath is not null)
        {
            flags |= HasRelativePath;
        }

        if (WorkingDirectory is not null)
        {
            flags |= HasWorkingDir;
        }

        if (Arguments is not null)
        {
            flags |= HasArguments;
        }

        if (IconLocation is not null)
        {
            flags |= HasIconLocation;
        }

        if (Unicode)
        {
            flags |= IsUnicode;
        }

        var buffer = new List<byte>(512);

        // ---- ShellLinkHeader（76 バイト）----
        AppendUInt32(buffer, OverrideHeaderSize ?? 0x4C);
        var clsid = (byte[])Clsid.Clone();
        if (CorruptClsid)
        {
            clsid[0] ^= 0xFF;
        }

        buffer.AddRange(clsid);
        AppendUInt32(buffer, flags);
        AppendUInt32(buffer, IsDirectory ? FileAttributeDirectory : FileAttributeNormal);
        AppendUInt64(buffer, CreationTime);
        AppendUInt64(buffer, AccessTime);
        AppendUInt64(buffer, WriteTime);
        AppendUInt32(buffer, 0);                 // FileSize
        AppendInt32(buffer, IconIndex);
        AppendUInt32(buffer, 1);                 // ShowCommand = SW_SHOWNORMAL
        AppendUInt16(buffer, HotKey);
        AppendUInt16(buffer, 0);                 // Reserved1
        AppendUInt32(buffer, 0);                 // Reserved2
        AppendUInt32(buffer, 0);                 // Reserved3

        // ---- LinkTargetIDList ----
        if (TargetIdListSize > 0)
        {
            AppendUInt16(buffer, (ushort)TargetIdListSize);
            buffer.AddRange(new byte[TargetIdListSize]);
        }

        // ---- LinkInfo ----
        if ((flags & HasLinkInfo) != 0)
        {
            buffer.AddRange(BuildLinkInfo());
        }

        // ---- StringData（LinkFlags の順どおり）----
        AppendStringData(buffer, Name);
        AppendStringData(buffer, RelativePath);
        AppendStringData(buffer, WorkingDirectory);
        AppendStringData(buffer, Arguments);
        AppendStringData(buffer, IconLocation);

        return [.. buffer];
    }

    private byte[] BuildLinkInfo()
    {
        var headerSize = LinkInfoUnicodeOffsets ? 0x24u : 0x1Cu;
        var body = new List<byte>();

        // 可変長部分は headerSize の直後から並べる。オフセットは LinkInfo の先頭から数える。
        uint volumeIdOffset = 0;
        uint localBasePathOffset = 0;
        uint cnrlOffset = 0;
        uint commonPathSuffixOffset = 0;
        uint localBasePathOffsetUnicode = 0;
        uint commonPathSuffixOffsetUnicode = 0;
        var linkInfoFlags = 0u;

        if (LocalBasePath is not null)
        {
            linkInfoFlags |= 0x00000001; // VolumeIDAndLocalBasePath

            // VolumeID は解析で使わないため最小構成のダミーを置く。
            volumeIdOffset = headerSize + (uint)body.Count;
            var volumeId = new List<byte>();
            AppendUInt32(volumeId, 0x14);      // VolumeIDSize
            AppendUInt32(volumeId, 3);         // DriveType = DRIVE_FIXED
            AppendUInt32(volumeId, 0);         // DriveSerialNumber
            AppendUInt32(volumeId, 0x10);      // VolumeLabelOffset
            AppendUInt32(volumeId, 0);         // 空のラベル
            body.AddRange(volumeId);

            // ANSI 版は VolumeIDAndLocalBasePath が立っていれば必ず存在する。
            // Unicode 版は LinkInfoHeaderSize が 0x24 以上のときに追加される、という関係。
            localBasePathOffset = headerSize + (uint)body.Count;
            body.AddRange(NullTerminated(LocalBasePath, unicode: false));

            if (LinkInfoUnicodeOffsets)
            {
                localBasePathOffsetUnicode = headerSize + (uint)body.Count;
                body.AddRange(NullTerminated(LocalBasePath, unicode: true));
            }
        }
        else if (NetName is not null)
        {
            linkInfoFlags |= 0x00000002; // CommonNetworkRelativeLinkAndPathSuffix
            cnrlOffset = headerSize + (uint)body.Count;
            body.AddRange(BuildCommonNetworkRelativeLink());
        }

        commonPathSuffixOffset = headerSize + (uint)body.Count;
        body.AddRange(NullTerminated(CommonPathSuffix, unicode: false));

        if (LinkInfoUnicodeOffsets)
        {
            commonPathSuffixOffsetUnicode = headerSize + (uint)body.Count;
            body.AddRange(NullTerminated(CommonPathSuffix, unicode: true));
        }

        var header = new List<byte>();
        AppendUInt32(header, headerSize + (uint)body.Count); // LinkInfoSize
        AppendUInt32(header, headerSize);
        AppendUInt32(header, linkInfoFlags);
        AppendUInt32(header, volumeIdOffset);
        AppendUInt32(header, localBasePathOffset);
        AppendUInt32(header, cnrlOffset);
        AppendUInt32(header, commonPathSuffixOffset);
        if (LinkInfoUnicodeOffsets)
        {
            AppendUInt32(header, localBasePathOffsetUnicode);
            AppendUInt32(header, commonPathSuffixOffsetUnicode);
        }

        header.AddRange(body);
        return [.. header];
    }

    private byte[] BuildCommonNetworkRelativeLink()
    {
        var body = new List<byte>();
        var headerSize = LinkInfoUnicodeOffsets ? 0x1Cu : 0x14u;

        uint netNameOffset;
        uint netNameOffsetUnicode = 0;

        if (LinkInfoUnicodeOffsets)
        {
            // NetNameOffset が 0x14 を超えると Unicode 版オフセットが存在する規約。
            netNameOffset = headerSize + (uint)body.Count;
            body.AddRange(NullTerminated(NetName!, unicode: false));

            netNameOffsetUnicode = headerSize + (uint)body.Count;
            body.AddRange(NullTerminated(NetName!, unicode: true));
        }
        else
        {
            netNameOffset = 0x14;
            body.AddRange(NullTerminated(NetName!, unicode: false));
        }

        var header = new List<byte>();
        AppendUInt32(header, headerSize + (uint)body.Count); // CommonNetworkRelativeLinkSize
        AppendUInt32(header, 0);                              // Flags（Device も NetType も持たない）
        AppendUInt32(header, netNameOffset);
        AppendUInt32(header, 0);                              // DeviceNameOffset
        AppendUInt32(header, 0);                              // NetworkProviderType
        if (LinkInfoUnicodeOffsets)
        {
            AppendUInt32(header, netNameOffsetUnicode);
            AppendUInt32(header, 0);                          // DeviceNameOffsetUnicode
        }

        header.AddRange(body);
        return [.. header];
    }

    private byte[] NullTerminated(string value, bool unicode) =>
        unicode
            ? [.. Encoding.Unicode.GetBytes(value), 0, 0]
            : [.. AnsiEncoding.GetBytes(value), 0];

    private void AppendStringData(List<byte> buffer, string? value)
    {
        if (value is null)
        {
            return;
        }

        // CountCharacters は Unicode なら文字数（バイト数はその 2 倍）。
        // ANSI では MS-SHLLINK の "number of characters" が多バイト文字で一意に定まらないため、
        // 実装上の通例に合わせてバイト数を書く。ShellLinkReader も同じ解釈で読む。
        var encoded = Unicode ? Encoding.Unicode.GetBytes(value) : AnsiEncoding.GetBytes(value);
        AppendUInt16(buffer, (ushort)(Unicode ? value.Length : encoded.Length));
        buffer.AddRange(encoded);
    }

    private static void AppendUInt16(List<byte> buffer, ushort value)
    {
        Span<byte> tmp = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(tmp, value);
        buffer.AddRange(tmp);
    }

    private static void AppendUInt32(List<byte> buffer, uint value)
    {
        Span<byte> tmp = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(tmp, value);
        buffer.AddRange(tmp);
    }

    private static void AppendInt32(List<byte> buffer, int value)
    {
        Span<byte> tmp = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(tmp, value);
        buffer.AddRange(tmp);
    }

    private static void AppendUInt64(List<byte> buffer, ulong value)
    {
        Span<byte> tmp = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(tmp, value);
        buffer.AddRange(tmp);
    }
}
