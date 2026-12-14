using Spellbook.Core.Domain;
using Spellbook.Core.Text;

namespace Spellbook.Core.Folders;

/// <summary>
/// フォルダパネルの 1 項目。
/// </summary>
/// <remarks>
/// <para>
/// **列挙で得た値だけを持つ。**名前・種別・更新日時・属性はすべて 1 回のディレクトリ走査
/// （<c>FindFirstFile</c>）で揃うため、1 件ずつ確認し直さない。
/// </para>
/// <para>
/// DB には保存しない。<c>recent_entries</c> とも <c>app_entries</c> とも関係がなく、
/// パネルを閉じれば捨てる。
/// </para>
/// </remarks>
public sealed record FolderEntry
{
    /// <summary>表示名（葉の名前）。</summary>
    public required string Name { get; init; }

    /// <summary>正規化した表示名。並べ替えと絞り込みに使う。</summary>
    public required string NameKey { get; init; }

    /// <summary>フルパス。</summary>
    public required string Path { get; init; }

    public required TargetKind Kind { get; init; }

    /// <summary>対象そのものの更新日時。<c>.lnk</c> 由来の値ではない。</summary>
    public required DateTimeOffset ModifiedAt { get; init; }

    /// <summary>
    /// ファイルの大きさ（バイト）。**フォルダでは <c>null</c>**。
    /// </summary>
    /// <remarks>
    /// <para>
    /// フォルダの大きさは配下の再帰列挙になり、1 階層 1 回だけという決まりを破る。
    /// ネットワーク上の場所では応答しなくなるので出さない。詳細パネルがフォルダの
    /// サイズを出さないのと同じ理由。
    /// </para>
    /// <para>
    /// **0 と「無い」を区別する。**空のファイルは 0 バイトで、フォルダの空欄とは意味が違う。
    /// </para>
    /// </remarks>
    public long? SizeBytes { get; init; }

    /// <summary>
    /// 隠し属性またはシステム属性が立っているか。
    /// </summary>
    /// <remarks>
    /// 2 つを分けて持たない。**画面での扱いが同じ**（設定 1 つで両方が出る／出ない）で、
    /// 分けても出し分けに使えないため。
    /// </remarks>
    public bool IsHidden { get; init; }

    public bool IsFolder => Kind == TargetKind.Folder;

    /// <summary>列挙で得た値から、正規化を済ませた項目を作る。</summary>
    public static FolderEntry Create(
        string path,
        TargetKind kind,
        DateTimeOffset modifiedAt,
        bool isHidden = false,
        string? name = null,
        long? sizeBytes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var leaf = name ?? TextNormalizer.GetDisplayName(path);

        return new FolderEntry
        {
            Name = leaf,
            NameKey = TextNormalizer.Normalize(leaf),
            Path = path,
            Kind = kind,
            ModifiedAt = modifiedAt,
            IsHidden = isHidden,

            // フォルダには大きさを持たせない。渡されても捨てる。
            SizeBytes = kind == TargetKind.Folder ? null : sizeBytes,
        };
    }
}
