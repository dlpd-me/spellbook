using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Spellbook.Core.Domain;
using Spellbook.Core.Time;
using Spellbook.Platform.Windows.Shell;

namespace Spellbook.App;

/// <summary>
/// 詳細パネルの中身を組み立てる。
/// </summary>
/// <remarks>
/// <para>
/// 値の書式だけを持ち、状態は持たない。<c>MainWindow</c> から呼んで <c>StackPanel</c> へ流し込む。
/// 文字列に落とす部分（<see cref="SizeText"/> など）は WinUI に依存しないので単体テストできる。
/// </para>
/// <para>
/// テンプレートではなくコードで組み立てているのは、**項目の数と有無が対象によって変わる**ため。
/// コメントや引数は空のことが多く、フォルダにはサイズが無い。XAML に全項目を置いて
/// 可視性を切り替えると、空行の詰めがテンプレート側とコード側に分かれて追いにくくなる。
/// </para>
/// </remarks>
internal static class DetailPresentation
{
    /// <summary>状態の表示（存在確認が返るまでは確認中）。</summary>
    public static string ExistenceText(TargetInspection? inspection) =>
        inspection?.Existence switch
        {
            null => "確認中…",
            ExistenceResult.Exists => "あり",
            ExistenceResult.Missing => "見つかりません",

            // **「無い」とは言わない**。届かなかっただけかもしれない。
            ExistenceResult.AccessDenied => "アクセスが拒否されました",
            _ => "アクセスできません",
        };

    /// <summary>
    /// サイズの表示。
    /// </summary>
    /// <remarks>
    /// フォルダと、確認できなかった対象では <c>null</c>（行ごと出さない）。
    /// 0 バイトは「不明」ではないので必ず出す。
    /// </remarks>
    public static string? SizeText(TargetInspection? inspection)
    {
        if (inspection?.SizeBytes is not { } bytes)
        {
            return null;
        }

        var text = bytes < 1024
            ? string.Create(CultureInfo.CurrentCulture, $"{bytes} バイト")
            : string.Create(CultureInfo.CurrentCulture, $"{Scale(bytes)}（{bytes:N0} バイト）");

        return text;

        static string Scale(long bytes)
        {
            string[] units = ["KB", "MB", "GB", "TB"];
            double value = bytes;
            var unit = -1;

            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }

            return string.Create(CultureInfo.CurrentCulture, $"{value:0.#} {units[unit]}");
        }
    }

    /// <summary>集約元のショートカットの件数表示。全件出ているなら <c>null</c>。</summary>
    public static string? HiddenShortcutText(TargetDetail detail)
    {
        ArgumentNullException.ThrowIfNull(detail);

        return detail.HiddenShortcutCount == 0
            ? null
            : string.Create(
                CultureInfo.CurrentCulture,
                $"ほか {detail.HiddenShortcutCount:N0} 件（最古 {detail.OldestUsedAt.ToString(Timestamps.DisplayFormat, CultureInfo.InvariantCulture)}）");
    }

    /// <summary>種別と拡張子の 1 行。</summary>
    public static string KindText(RecentEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        return entry.TargetKind == TargetKind.Folder
            ? "フォルダ"
            : entry.Extension.Length == 0 ? "ファイル" : $"ファイル ・ .{entry.Extension}";
    }

    /// <summary>パネルへ並べる要素を作る。</summary>
    /// <summary>
    /// 非表示の理由の説明。表示されているなら <c>null</c>。
    /// </summary>
    /// <remarks>
    /// **どの指定で隠れているかを出す。**フォルダ配下の指定で隠れている場合、解除すると
    /// 同じフォルダ配下すべてが表示へ戻るため、対象パスとは別のパスを見せる必要がある。
    /// </remarks>
    public static string? HiddenReasonText(HiddenRule? rule) =>
        rule?.Scope switch
        {
            null => null,
            HiddenScope.Subtree => $"フォルダ配下の指定: {rule.Path}",
            _ => $"このファイルの指定: {rule.Path}",
        };

    public static IEnumerable<UIElement> Build(
        TargetDetail detail,
        TargetInspection? inspection,
        HiddenRule? hiddenBy = null)
    {
        ArgumentNullException.ThrowIfNull(detail);

        var latest = detail.Latest;

        yield return Heading(latest.DisplayName, 16);
        yield return Caption(KindText(latest));
        yield return Separator();

        // 非表示は見出しのすぐ下に置く。既定の一覧に出ない理由なので、
        // 他の値より先に目へ入る必要がある。
        yield return Label("表示");
        yield return Value(hiddenBy is null ? "表示" : "非表示");

        if (HiddenReasonText(hiddenBy) is { } reason)
        {
            yield return Caption(reason);
        }

        yield return Separator();

        // 対象パスは省略せず折り返す。ラベルは値の上に置く。
        yield return Label("対象パス");
        yield return Value(latest.TargetPath, wrap: true);
        yield return Separator();

        yield return Label("状態");
        yield return Value(ExistenceText(inspection));

        if (SizeText(inspection) is { } size)
        {
            yield return Label("サイズ");
            yield return Value(size);
        }

        yield return Label("最終アクセス（ショートカット）");
        yield return Value(Format(latest.LastUsedAt));

        if (latest.LinkDescription.Length > 0)
        {
            yield return Label("コメント");
            yield return Value(latest.LinkDescription, wrap: true);
        }

        if (latest.LinkWorkingDirectory.Length > 0)
        {
            yield return Label("作業フォルダー");
            yield return Value(latest.LinkWorkingDirectory, wrap: true);
        }

        if (latest.LinkArguments.Length > 0)
        {
            yield return Label("引数");
            yield return Value(latest.LinkArguments, wrap: true);
        }

        // 対象の日時（要件「詳細パネル」）。
        //
        // **対象そのものから読んだ値を出す。**パネルを開いた時点で存在確認しており、
        // 同じアクセスで取れている。`.lnk` のヘッダにも同じ 3 つがあるが、あちらは
        // ショートカットが書き換わった時点のスナップショットで、現在の値とは限らない。
        //
        // 対象を読めなかったとき（Missing / アクセス不可）だけ、`.lnk` の値へ落とす。
        // 「いつまで在ったか」は残しておきたいので、断りを添えて出す。
        if (inspection?.HasTimestamps == true)
        {
            yield return Separator();
            yield return Heading("対象の日時", 13);

            foreach (var element in Optional("作成日時", inspection.CreatedAt))
            {
                yield return element;
            }

            foreach (var element in Optional("更新日時", inspection.ModifiedAt))
            {
                yield return element;
            }

            foreach (var element in Optional("アクセス日時", inspection.AccessedAt))
            {
                yield return element;
            }
        }
        else if (latest.LinkCreatedAt is not null
            || latest.LinkModifiedAt is not null
            || latest.LinkAccessedAt is not null)
        {
            yield return Separator();
            yield return Heading(
                "対象の日時（最後に記録した値）",
                13,
                tooltip: "対象を読めなかったため、ショートカットに記録されている値を出している。"
                    + "ショートカットが書き換わった時点のもので、現在の値とは限らない。");

            foreach (var element in Optional("作成日時", latest.LinkCreatedAt))
            {
                yield return element;
            }

            foreach (var element in Optional("更新日時", latest.LinkModifiedAt))
            {
                yield return element;
            }

            foreach (var element in Optional("アクセス日時", latest.LinkAccessedAt))
            {
                yield return element;
            }
        }

        yield return Separator();
        yield return Heading("このパスを指すショートカット", 13);

        foreach (var shortcut in detail.RecentShortcuts)
        {
            yield return Value($"{Format(shortcut.LastUsedAt)}　{Path.GetFileName(shortcut.ShortcutPath)}");
        }

        if (HiddenShortcutText(detail) is { } hidden)
        {
            yield return Caption(hidden);
        }
    }

    private static IEnumerable<UIElement> Optional(string label, DateTimeOffset? value)
    {
        if (value is null)
        {
            yield break;
        }

        yield return Label(label);
        yield return Value(Format(value.Value));
    }

    /// <summary>パネルの日時は秒まで出す。プロパティと突き合わせるため（<c>Timestamps.DetailFormat</c>）。</summary>
    private static string Format(DateTimeOffset value) =>
        value.ToString(Timestamps.DetailFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// 節の区切り。
    /// </summary>
    /// <remarks>
    /// 項目が縦に続くだけだと、どこまでが 1 つのまとまりか読み取れない。
    /// 見出しの前に置いて、区切りと見出しで 1 組にする。
    /// </remarks>
    private static Border Separator() =>
        new()
        {
            Height = 1,
            Margin = new Thickness(0, 10, 0, 2),
            Style = ThemedStyle("DetailSeparatorStyle"),
        };

    /// <summary>
    /// App.xaml の色のスタイルを取る。
    /// </summary>
    /// <remarks>
    /// **筆（Brush）を <c>Application.Current.Resources</c> から直接取って入れてはいけない。**
    /// 取れるのは起動時のアプリの配色の筆で、ウィンドウの配色（配色の設定、OS の明暗の
    /// 切り替え）と食い違う。ライトのウィンドウに暗い地色と暗い文字が出て読めなくなる。
    /// スタイルの Setter に書いた ThemeResource は、当てた要素の配色で解決される。
    /// </remarks>
    private static Style ThemedStyle(string key) => (Style)Application.Current.Resources[key];

    private static TextBlock Heading(string text, double fontSize, string? tooltip = null)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
        };

        if (tooltip is not null)
        {
            ToolTipService.SetToolTip(block, tooltip);
        }

        return block;
    }

    private static TextBlock Caption(string text) =>
        new()
        {
            Text = text,
            FontSize = 10.667,
            TextWrapping = TextWrapping.Wrap,
            Style = ThemedStyle("DetailCaptionStyle"),
        };

    private static TextBlock Label(string text) =>
        new()
        {
            Text = text,
            FontSize = 10.667,
            Margin = new Thickness(0, 6, 0, 0),
            Style = ThemedStyle("DetailLabelStyle"),
        };

    private static TextBlock Value(string text, bool wrap = false) =>
        new()
        {
            Text = text,
            FontSize = 12,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            IsTextSelectionEnabled = true,
        };
}
