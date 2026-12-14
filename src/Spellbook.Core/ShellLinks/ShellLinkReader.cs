using System.Buffers.Binary;
using System.Text;
using Spellbook.Core.Time;

namespace Spellbook.Core.ShellLinks;

/// <summary>
/// <c>.lnk</c> のバイト列を MS-SHLLINK に従って解析する。
/// </summary>
/// <remarks>
/// <para>
/// バイト列 → 構造体の純粋な変換として実装し、Windows API にもファイルシステム API にも依存しない。
/// <c>IShellLink::Resolve</c> は呼ばない。
/// </para>
/// <para>
/// 例外は投げず <see cref="ShellLinkReadResult"/> で返す。壊れた <c>.lnk</c> は Recent フォルダに
/// 普通に現れるため、失敗は例外ではなく通常の結果として扱う。
/// </para>
/// </remarks>
public static class ShellLinkReader
{
    private const int HeaderSize = 0x4C;

    /// <summary><c>ShellLinkHeader.LinkCLSID</c> の期待値 00021401-0000-0000-C000-000000000046。</summary>
    private static ReadOnlySpan<byte> LinkClsid =>
    [
        0x01, 0x14, 0x02, 0x00,
        0x00, 0x00,
        0x00, 0x00,
        0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46,
    ];

    [Flags]
    private enum LinkFlags : uint
    {
        HasLinkTargetIDList = 0x00000001,
        HasLinkInfo = 0x00000002,
        HasName = 0x00000004,
        HasRelativePath = 0x00000008,
        HasWorkingDir = 0x00000010,
        HasArguments = 0x00000020,
        HasIconLocation = 0x00000040,
        IsUnicode = 0x00000080,
    }

    private const uint LinkInfoVolumeIdAndLocalBasePath = 0x00000001;
    private const uint LinkInfoCommonNetworkRelativeLinkAndPathSuffix = 0x00000002;
    private const uint FileAttributeDirectory = 0x00000010;

    /// <summary>
    /// <c>IsUnicode</c> が立っていない <c>.lnk</c> の文字列に使う既定のエンコーディング。
    /// </summary>
    /// <remarks>
    /// MS-SHLLINK は「システム既定のコードページ」と定めるが、Core は OS に依存できない。
    /// Windows 上では <see cref="Read(ReadOnlySpan{byte}, Encoding)"/> に
    /// ANSI コードページのエンコーディングを渡すこと。
    /// </remarks>
    public static Encoding DefaultAnsiEncoding => Encoding.Latin1;

    public static ShellLinkReadResult Read(ReadOnlySpan<byte> bytes) =>
        Read(bytes, DefaultAnsiEncoding);

    public static ShellLinkReadResult Read(ReadOnlySpan<byte> bytes, Encoding ansiEncoding)
    {
        ArgumentNullException.ThrowIfNull(ansiEncoding);

        if (bytes.Length < HeaderSize)
        {
            return ShellLinkReadResult.Failure(ShellLinkReadError.Truncated);
        }

        if (BinaryPrimitives.ReadUInt32LittleEndian(bytes) != HeaderSize
            || !bytes.Slice(0x04, 16).SequenceEqual(LinkClsid))
        {
            return ShellLinkReadResult.Failure(ShellLinkReadError.InvalidSignature);
        }

        var flags = (LinkFlags)BinaryPrimitives.ReadUInt32LittleEndian(bytes[0x14..]);
        var fileAttributes = BinaryPrimitives.ReadUInt32LittleEndian(bytes[0x18..]);
        var creationTime = ToLocalTime(BinaryPrimitives.ReadUInt64LittleEndian(bytes[0x1C..]));
        var accessTime = ToLocalTime(BinaryPrimitives.ReadUInt64LittleEndian(bytes[0x24..]));
        var writeTime = ToLocalTime(BinaryPrimitives.ReadUInt64LittleEndian(bytes[0x2C..]));
        var iconIndex = BinaryPrimitives.ReadInt32LittleEndian(bytes[0x38..]);
        var hotKey = BinaryPrimitives.ReadUInt16LittleEndian(bytes[0x40..]);

        var offset = HeaderSize;

        // LinkTargetIDList はサイズだけ使って読み飛ばす。
        if (flags.HasFlag(LinkFlags.HasLinkTargetIDList))
        {
            if (!TryAdvance(bytes, ref offset, 2))
            {
                return ShellLinkReadResult.Failure(ShellLinkReadError.Truncated);
            }

            var idListSize = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(offset - 2)..]);
            if (!TryAdvance(bytes, ref offset, idListSize))
            {
                return ShellLinkReadResult.Failure(ShellLinkReadError.Truncated);
            }
        }

        var targetPath = string.Empty;
        if (flags.HasFlag(LinkFlags.HasLinkInfo))
        {
            var linkInfoStart = offset;
            if (linkInfoStart + 4 > bytes.Length)
            {
                return ShellLinkReadResult.Failure(ShellLinkReadError.Truncated);
            }

            var linkInfoSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[linkInfoStart..]);
            if (linkInfoSize < 0x1C || linkInfoStart + (long)linkInfoSize > bytes.Length)
            {
                return ShellLinkReadResult.Failure(ShellLinkReadError.Truncated);
            }

            if (!TryReadLinkInfo(bytes.Slice(linkInfoStart, (int)linkInfoSize), ansiEncoding, out targetPath))
            {
                return ShellLinkReadResult.Failure(ShellLinkReadError.Truncated);
            }

            offset = linkInfoStart + (int)linkInfoSize;
        }

        if (targetPath.Length == 0)
        {
            return ShellLinkReadResult.Failure(ShellLinkReadError.NoTargetPath);
        }

        // StringData は LinkFlags の順どおりに消費する。飛ばすと後続がずれる。
        var encoding = flags.HasFlag(LinkFlags.IsUnicode) ? Encoding.Unicode : ansiEncoding;
        var isUnicode = flags.HasFlag(LinkFlags.IsUnicode);

        if (!TryReadStringData(bytes, ref offset, flags, LinkFlags.HasName, isUnicode, encoding, out var name)
            || !TryReadStringData(bytes, ref offset, flags, LinkFlags.HasRelativePath, isUnicode, encoding, out var relativePath)
            || !TryReadStringData(bytes, ref offset, flags, LinkFlags.HasWorkingDir, isUnicode, encoding, out var workingDirectory)
            || !TryReadStringData(bytes, ref offset, flags, LinkFlags.HasArguments, isUnicode, encoding, out var arguments)
            || !TryReadStringData(bytes, ref offset, flags, LinkFlags.HasIconLocation, isUnicode, encoding, out var iconLocation))
        {
            return ShellLinkReadResult.Failure(ShellLinkReadError.Truncated);
        }

        return ShellLinkReadResult.Success(new ShellLinkData
        {
            TargetPath = targetPath,
            IsDirectory = (fileAttributes & FileAttributeDirectory) != 0,
            FileAttributes = fileAttributes,
            HotKey = hotKey,
            CreationTime = creationTime,
            AccessTime = accessTime,
            WriteTime = writeTime,
            Name = name,
            RelativePath = relativePath,
            WorkingDirectory = workingDirectory,
            Arguments = arguments,
            IconLocation = iconLocation,
            IconIndex = iconIndex,
        });
    }

    /// <summary>
    /// <c>LinkInfo</c> から対象パスを組み立てる。
    /// </summary>
    /// <param name="linkInfo"><c>LinkInfo</c> の先頭から <c>LinkInfoSize</c> バイト分。</param>
    private static bool TryReadLinkInfo(ReadOnlySpan<byte> linkInfo, Encoding ansiEncoding, out string targetPath)
    {
        targetPath = string.Empty;

        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[0x04..]);
        var linkInfoFlags = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[0x08..]);
        var localBasePathOffset = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[0x10..]);
        var cnrlOffset = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[0x14..]);
        var commonPathSuffixOffset = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[0x18..]);

        // ヘッダが 0x24 以上のときだけ Unicode 版のオフセットが存在する。
        var hasUnicodeOffsets = headerSize >= 0x24 && linkInfo.Length >= 0x24;
        uint localBasePathOffsetUnicode = 0;
        uint commonPathSuffixOffsetUnicode = 0;
        if (hasUnicodeOffsets)
        {
            localBasePathOffsetUnicode = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[0x1C..]);
            commonPathSuffixOffsetUnicode = BinaryPrimitives.ReadUInt32LittleEndian(linkInfo[0x20..]);
        }

        string basePath;
        if ((linkInfoFlags & LinkInfoVolumeIdAndLocalBasePath) != 0)
        {
            if (!TryReadPathPart(
                    linkInfo, localBasePathOffset, localBasePathOffsetUnicode, hasUnicodeOffsets, ansiEncoding, out basePath))
            {
                return false;
            }
        }
        else if ((linkInfoFlags & LinkInfoCommonNetworkRelativeLinkAndPathSuffix) != 0)
        {
            if (!TryReadNetName(linkInfo, cnrlOffset, ansiEncoding, out basePath))
            {
                return false;
            }
        }
        else
        {
            // 対象パスを持たない LinkInfo。呼び出し元が NoTargetPath として扱う。
            return true;
        }

        if (!TryReadPathPart(
                linkInfo, commonPathSuffixOffset, commonPathSuffixOffsetUnicode, hasUnicodeOffsets, ansiEncoding, out var suffix))
        {
            return false;
        }

        targetPath = Combine(basePath, suffix);
        return true;
    }

    /// <summary>
    /// <c>CommonNetworkRelativeLink</c> から <c>NetName</c> を取り出し、UNC パスの基底とする。
    /// </summary>
    private static bool TryReadNetName(ReadOnlySpan<byte> linkInfo, uint cnrlOffset, Encoding ansiEncoding, out string netName)
    {
        netName = string.Empty;

        if (cnrlOffset == 0 || cnrlOffset + 0x14 > (uint)linkInfo.Length)
        {
            return false;
        }

        var cnrl = linkInfo[(int)cnrlOffset..];
        var cnrlSize = BinaryPrimitives.ReadUInt32LittleEndian(cnrl);
        if (cnrlSize < 0x14 || cnrlSize > (uint)cnrl.Length)
        {
            return false;
        }

        cnrl = cnrl[..(int)cnrlSize];
        var netNameOffset = BinaryPrimitives.ReadUInt32LittleEndian(cnrl[0x08..]);

        // NetNameOffset が 0x14 を超える場合のみ Unicode 版のオフセットが存在する。
        if (netNameOffset > 0x14 && cnrl.Length >= 0x18)
        {
            var netNameOffsetUnicode = BinaryPrimitives.ReadUInt32LittleEndian(cnrl[0x14..]);
            if (netNameOffsetUnicode != 0
                && TryReadNullTerminated(cnrl, netNameOffsetUnicode, Encoding.Unicode, unicode: true, out netName))
            {
                return true;
            }
        }

        return TryReadNullTerminated(cnrl, netNameOffset, ansiEncoding, unicode: false, out netName);
    }

    /// <summary>
    /// <c>LocalBasePath</c> / <c>CommonPathSuffix</c> を読む。Unicode 版があればそちらを優先する。
    /// </summary>
    private static bool TryReadPathPart(
        ReadOnlySpan<byte> linkInfo,
        uint ansiOffset,
        uint unicodeOffset,
        bool hasUnicodeOffsets,
        Encoding ansiEncoding,
        out string value)
    {
        if (hasUnicodeOffsets && unicodeOffset != 0)
        {
            return TryReadNullTerminated(linkInfo, unicodeOffset, Encoding.Unicode, unicode: true, out value);
        }

        if (ansiOffset == 0)
        {
            value = string.Empty;
            return true;
        }

        return TryReadNullTerminated(linkInfo, ansiOffset, ansiEncoding, unicode: false, out value);
    }

    private static bool TryReadNullTerminated(
        ReadOnlySpan<byte> buffer,
        uint offset,
        Encoding encoding,
        bool unicode,
        out string value)
    {
        value = string.Empty;

        if (offset >= (uint)buffer.Length)
        {
            return false;
        }

        var span = buffer[(int)offset..];

        if (unicode)
        {
            for (var i = 0; i + 1 < span.Length; i += 2)
            {
                if (span[i] == 0 && span[i + 1] == 0)
                {
                    value = encoding.GetString(span[..i]);
                    return true;
                }
            }

            return false;
        }

        var terminator = span.IndexOf((byte)0);
        if (terminator < 0)
        {
            return false;
        }

        value = encoding.GetString(span[..terminator]);
        return true;
    }

    /// <summary>
    /// <c>StringData</c> を 1 つ読む。対応するフラグが立っていなければ何も消費しない。
    /// </summary>
    /// <remarks>
    /// 先頭 2 バイトは <c>CountCharacters</c>。Unicode なら文字数なので 2 倍のバイト数を消費する。
    /// ANSI では MS-SHLLINK の "number of characters" が多バイト文字で一意に定まらないため、
    /// 実装上の通例に従いバイト数として扱う。
    /// </remarks>
    private static bool TryReadStringData(
        ReadOnlySpan<byte> bytes,
        ref int offset,
        LinkFlags flags,
        LinkFlags required,
        bool isUnicode,
        Encoding encoding,
        out string value)
    {
        value = string.Empty;
        if (!flags.HasFlag(required))
        {
            return true;
        }

        if (offset + 2 > bytes.Length)
        {
            return false;
        }

        var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
        offset += 2;

        var byteLength = isUnicode ? count * 2 : count;
        if (offset + byteLength > bytes.Length)
        {
            return false;
        }

        value = encoding.GetString(bytes.Slice(offset, byteLength));
        offset += byteLength;
        return true;
    }

    private static bool TryAdvance(ReadOnlySpan<byte> bytes, ref int offset, int count)
    {
        if (count < 0 || offset + count > bytes.Length)
        {
            return false;
        }

        offset += count;
        return true;
    }

    /// <summary>
    /// FILETIME をローカル日時へ変換する。0 は「値なし」として <c>null</c> を返す。
    /// </summary>
    private static DateTimeOffset? ToLocalTime(ulong fileTime)
    {
        if (fileTime == 0)
        {
            return null;
        }

        try
        {
            var utc = DateTime.FromFileTimeUtc((long)fileTime);
            return Timestamps.TruncateToMilliseconds(new DateTimeOffset(utc).ToLocalTime());
        }
        catch (ArgumentOutOfRangeException)
        {
            // 範囲外の FILETIME。捏造せず「値なし」にする。
            return null;
        }
    }

    /// <summary>
    /// 基底パスと <c>CommonPathSuffix</c> を連結する。
    /// </summary>
    /// <remarks>
    /// MS-SHLLINK は単純連結（UNC は区切りを 1 つ挟む）と定めるが、
    /// 区切りを持たない生成元があるため、重複も欠落もしないように補う。
    /// </remarks>
    private static string Combine(string basePath, string suffix)
    {
        if (suffix.Length == 0)
        {
            return basePath;
        }

        if (basePath.Length == 0)
        {
            return suffix;
        }

        var baseEndsWithSeparator = basePath[^1] is '\\' or '/';
        var suffixStartsWithSeparator = suffix[0] is '\\' or '/';

        if (baseEndsWithSeparator && suffixStartsWithSeparator)
        {
            return basePath + suffix[1..];
        }

        if (!baseEndsWithSeparator && !suffixStartsWithSeparator)
        {
            return basePath + "\\" + suffix;
        }

        return basePath + suffix;
    }
}
