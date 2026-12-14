using Spellbook.Core.Text;

namespace Spellbook.Core.Domain;

/// <summary>
/// 非表示の指定 1 件（<c>hidden_rules</c> の 1 行）。
/// </summary>
/// <remarks>
/// <para>
/// **これが真値で、<c>recent_entries.target_visible</c> はその写し**。
/// 列だけでは、指定より後に同期で現れたレコードへ指定を及ぼせない。
/// </para>
/// <para>
/// 一意キーは <see cref="PathKey"/> と <see cref="Scope"/> の組。同じパスに対して
/// ファイル指定とフォルダ配下指定の両方を持てる。
/// </para>
/// </remarks>
public sealed record HiddenRule
{
    /// <summary>DB の行 ID。まだ保存していない指定では 0。</summary>
    public long Id { get; init; }

    /// <summary>正規化した指定パス。<c>target_path_key</c> と同じ正規化を通す。</summary>
    public required string PathKey { get; init; }

    /// <summary>指定したパス（原文のまま）。一覧の表示に使う。</summary>
    public required string Path { get; init; }

    /// <summary>
    /// 前方一致に使う接頭辞。<see cref="PathKey"/> に区切りを足したもの。
    /// </summary>
    /// <remarks>
    /// <see cref="Scope"/> が <see cref="HiddenScope.Exact"/> のときは使わないが、列としては常に持つ。
    /// SQL と C# で同じ値を使うため、組み立ては <see cref="HiddenRuleMatcher.BuildPathPrefix"/> に一本化する。
    /// </remarks>
    public required string PathPrefix { get; init; }

    public required HiddenScope Scope { get; init; }

    /// <summary>指定した日時（ローカル）。一覧の並びの第一キー。</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// 正規化と接頭辞の組み立てを済ませた指定を作る。
    /// </summary>
    /// <param name="path">利用者が指定したパス（原文）。</param>
    /// <param name="scope">及ぶ範囲。</param>
    /// <param name="createdAt">指定した日時。</param>
    public static HiddenRule Create(string path, HiddenScope scope, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(path);

        var pathKey = TextNormalizer.NormalizePath(path);

        return new HiddenRule
        {
            PathKey = pathKey,
            Path = path,
            PathPrefix = HiddenRuleMatcher.BuildPathPrefix(pathKey),
            Scope = scope,
            CreatedAt = createdAt,
        };
    }
}
