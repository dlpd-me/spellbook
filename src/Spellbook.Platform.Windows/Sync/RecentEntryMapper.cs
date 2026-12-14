using System.Runtime.Versioning;
using System.Text;
using Spellbook.Core.Domain;
using Spellbook.Core.ShellLinks;
using Spellbook.Core.Text;

namespace Spellbook.Platform.Windows.Sync;

/// <summary>
/// <c>.lnk</c> の解析結果とファイル属性から <see cref="RecentEntry"/> を作る。
/// </summary>
[SupportedOSPlatform("windows")]
public static class RecentEntryMapper
{
    private static readonly Lazy<Encoding> AnsiEncoding = new(() =>
    {
        // 実物の Recent の .lnk は LinkInfoHeaderSize = 0x1C で、対象パスをシステム既定の
        // コードページで格納する。既定の Latin1 のままだと非 ASCII のパスが壊れる。
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        try
        {
            return Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
        }
        catch (NotSupportedException)
        {
            return ShellLinkReader.DefaultAnsiEncoding;
        }
        catch (ArgumentException)
        {
            return ShellLinkReader.DefaultAnsiEncoding;
        }
    });

    /// <summary>システム既定の ANSI コードページのエンコーディング。</summary>
    public static Encoding SystemAnsiEncoding => AnsiEncoding.Value;

    /// <summary>
    /// 解析結果とショートカットファイル自身の属性を突き合わせる。
    /// </summary>
    /// <param name="link"><c>.lnk</c> の内部データ。</param>
    /// <param name="shortcutPath"><c>.lnk</c> のフルパス。</param>
    /// <param name="shortcutCreatedAt"><c>.lnk</c> 自身の作成日時（フォルダ列挙で取得済み）。</param>
    /// <param name="shortcutModifiedAt"><c>.lnk</c> 自身の更新日時（同上）。</param>
    /// <param name="syncedAt">同期を実行した時刻。</param>
    public static RecentEntry ToEntry(
        ShellLinkData link,
        string shortcutPath,
        DateTimeOffset shortcutCreatedAt,
        DateTimeOffset shortcutModifiedAt,
        DateTimeOffset syncedAt)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(shortcutPath);

        var kind = link.IsDirectory ? TargetKind.Folder : TargetKind.File;

        return RecentEntryFactory.WithDerived(new RecentEntry
        {
            // 派生列は WithDerived が計算する。
            ShortcutCreatedDate = 0,
            TargetPathKey = string.Empty,
            DisplayNameKey = string.Empty,
            LastUsedDate = 0,

            TargetPath = link.TargetPath,
            DisplayName = TextNormalizer.GetDisplayName(link.TargetPath),
            TargetKind = kind,
            Extension = kind == TargetKind.Folder ? string.Empty : TextNormalizer.GetExtension(link.TargetPath),

            ShortcutPath = shortcutPath,
            ShortcutCreatedAt = shortcutCreatedAt,
            ShortcutModifiedAt = shortcutModifiedAt,

            LinkDescription = link.Name,
            LinkWorkingDirectory = link.WorkingDirectory,
            LinkArguments = link.Arguments,
            LinkHotkey = link.HotKey,
            LinkCreatedAt = link.CreationTime,
            LinkModifiedAt = link.WriteTime,
            LinkAccessedAt = link.AccessTime,

            // ICON_LOCATION があればその値、なければ対象パスと 0。
            IconSourcePath = link.IconLocation.Length > 0 ? link.IconLocation : link.TargetPath,
            IconIndex = link.IconLocation.Length > 0 ? link.IconIndex : 0,

            LastUsedAt = RecentEntryFactory.ResolveLastUsedAt(shortcutModifiedAt, link.AccessTime, shortcutCreatedAt),
            LastSyncedAt = syncedAt,

            // 同期では存在確認をしない。常に Unknown で登録する。
            LinkState = LinkState.Unknown,
        });
    }
}
