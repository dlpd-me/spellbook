namespace Spellbook.Core.ShellLinks;

/// <summary>
/// <c>.lnk</c> のバイト列から取り出した値。
/// </summary>
/// <remarks>
/// Target パスの解決（<c>IShellLink::Resolve</c>）は行わない。ここにある値は、
/// ファイルの先頭から順に読むだけで得られるものに限る。
/// </remarks>
public sealed record ShellLinkData
{
    /// <summary><c>LinkInfo</c> から組み立てた対象パス。</summary>
    public required string TargetPath { get; init; }

    /// <summary>ヘッダの <c>FileAttributes</c> に <c>FILE_ATTRIBUTE_DIRECTORY</c> があるか。</summary>
    public required bool IsDirectory { get; init; }

    /// <summary>ヘッダの <c>FileAttributes</c>（生値）。</summary>
    public uint FileAttributes { get; init; }

    /// <summary>ヘッダの <c>HotKey</c>（16 bit 生値、0 = なし）。</summary>
    public int HotKey { get; init; }

    /// <summary>ヘッダの <c>CreationTime</c>。0 のときは <c>null</c>。</summary>
    public DateTimeOffset? CreationTime { get; init; }

    /// <summary>ヘッダの <c>AccessTime</c>。同上。</summary>
    public DateTimeOffset? AccessTime { get; init; }

    /// <summary>ヘッダの <c>WriteTime</c>。同上。</summary>
    public DateTimeOffset? WriteTime { get; init; }

    /// <summary>StringData の <c>NAME_STRING</c>（コメント）。なければ空文字。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>StringData の <c>RELATIVE_PATH</c>。読み飛ばすが、検証のため保持する。</summary>
    public string RelativePath { get; init; } = string.Empty;

    /// <summary>StringData の <c>WORKING_DIR</c>。</summary>
    public string WorkingDirectory { get; init; } = string.Empty;

    /// <summary>StringData の <c>COMMAND_LINE_ARGUMENTS</c>。</summary>
    public string Arguments { get; init; } = string.Empty;

    /// <summary>StringData の <c>ICON_LOCATION</c>。なければ空文字。</summary>
    public string IconLocation { get; init; } = string.Empty;

    /// <summary>ヘッダの <c>IconIndex</c>。</summary>
    public int IconIndex { get; init; }
}
