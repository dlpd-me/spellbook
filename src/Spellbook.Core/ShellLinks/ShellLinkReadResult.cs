using System.Diagnostics.CodeAnalysis;

namespace Spellbook.Core.ShellLinks;

/// <summary>解析に失敗した理由。</summary>
public enum ShellLinkReadError
{
    None = 0,

    /// <summary>ヘッダサイズ・シグネチャ・CLSID のいずれかが不正。</summary>
    InvalidSignature,

    /// <summary>構造が途中で切れている、またはサイズ指定が矛盾している。</summary>
    Truncated,

    /// <summary><c>LinkInfo</c> から対象パスを取り出せない。</summary>
    NoTargetPath,
}

/// <summary>
/// <see cref="ShellLinkReader"/> の結果。パーサは例外を投げずこの型で返す。
/// </summary>
public sealed record ShellLinkReadResult
{
    private ShellLinkReadResult(ShellLinkData? data, ShellLinkReadError error)
    {
        Data = data;
        Error = error;
    }

    public ShellLinkData? Data { get; }

    public ShellLinkReadError Error { get; }

    [MemberNotNullWhen(true, nameof(Data))]
    public bool IsSuccess => Error == ShellLinkReadError.None;

    public static ShellLinkReadResult Success(ShellLinkData data) =>
        new(data, ShellLinkReadError.None);

    public static ShellLinkReadResult Failure(ShellLinkReadError error) =>
        new(null, error);
}
