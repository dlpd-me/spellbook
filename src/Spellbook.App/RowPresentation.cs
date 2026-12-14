using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Runtime.Versioning;
using Microsoft.UI.Xaml.Media.Imaging;
using Spellbook.App.ViewModels;
using Spellbook.Core.Domain;
using Spellbook.Core.Text;
using Spellbook.Platform.Windows.Icons;

namespace Spellbook.App;

/// <summary>
/// 一覧 1 行の表示に必要な変換。
/// </summary>
[SupportedOSPlatform("windows")]
public static class RowPresentation
{
    /// <summary>表示するパス。対象自身の名前を除いた親ディレクトリ。</summary>
    public static string ParentPath(string targetPath) =>
        PathEllipsizer.GetParentDirectory(targetPath);

    /// <summary>パスの左に出す最終アクセス日時。</summary>
    public static string LastUsedText(DateTimeOffset lastUsedAt) =>
        Spellbook.Core.Time.Timestamps.FormatForDisplay(lastUsedAt);

    /// <summary>パスの文字寸法（実効ピクセル）。<c>MainWindow.xaml</c> の <c>PathText</c> と揃える。</summary>
    public const double PathFontSize = 10.667;

    /// <summary>
    /// 幅に収まる形へ省略する。
    /// </summary>
    /// <param name="targetPath">対象パス。</param>
    /// <param name="availableWidth">表示できる幅（ピクセル）。</param>
    /// <param name="fontSize">パスの文字寸法（実効ピクセル）。</param>
    /// <remarks>
    /// <para>
    /// 幅の見積もりは <see cref="TextWidthEstimator"/> が文字種ごとに積算する。
    /// **1 文字あたりの平均で割らない**。小文字中心のパスで幅を過大に見積もり、
    /// 余裕があるのに短縮していた。
    /// </para>
    /// <para>
    /// 概算である点は変わらない。収まらなかった分は <c>TextTrimming</c> が引き受ける。
    /// 中央省略で文字を欠けさせないことは <see cref="PathEllipsizer"/> 側が保証している。
    /// </para>
    /// </remarks>
    public static string EllipsizedPath(string targetPath, double availableWidth, double fontSize = PathFontSize)
    {
        if (availableWidth <= 0 || fontSize <= 0)
        {
            return ParentPath(targetPath);
        }

        return PathEllipsizer.Ellipsize(
            targetPath,
            candidate => TextWidthEstimator.Estimate(candidate, fontSize) <= availableWidth);
    }

    /// <summary>
    /// **対象自身を含めた**フルパスを、幅に収まる形へ省略する（フォルダパネルのヘッダ）。
    /// </summary>
    /// <remarks>
    /// <see cref="EllipsizedPath"/> は末尾セグメント（対象の名前）を落とした親を返す。
    /// フォルダパネルが出すのは**いま開いている階層そのもの**なので、落とされては困る。
    /// 仮の葉を足してから同じ省略へ通し、1 段ずつ落とすこととルートを残すことを
    /// そのまま使う。返る文字列は末尾に区切りが付く。
    /// </remarks>
    public static string EllipsizedFullPath(string folderPath, double availableWidth, double fontSize = PathFontSize)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);

        var withLeaf = Spellbook.Core.Folders.FolderPath.Combine(folderPath, "*");
        return EllipsizedPath(withLeaf, availableWidth, fontSize);
    }

    /// <summary>
    /// 一覧の 1 行に収まる大きさの表示。
    /// </summary>
    /// <param name="sizeBytes">大きさ。フォルダと親への行では <c>null</c>。</param>
    /// <returns>持たない場合は空文字。**行ごと空けるのではなく欄だけ空ける。**</returns>
    /// <remarks>
    /// <para>
    /// 詳細パネル（<see cref="DetailPresentation.SizeText"/>）は
    /// 「1.5 MB（1,572,864 バイト）」のように正確な値を併記するが、**1 行 32 の欄には入らない**。
    /// ここでは丸めた表記だけを出す。正確な値が要るときは詳細パネルを開く。
    /// </para>
    /// <para>
    /// **0 バイトも出す。**空のファイルであることと、フォルダで欄が無いことは別の意味。
    /// </para>
    /// </remarks>
    public static string CompactSize(long? sizeBytes)
    {
        if (sizeBytes is not { } bytes)
        {
            return string.Empty;
        }

        if (bytes < 1024)
        {
            return string.Create(CultureInfo.CurrentCulture, $"{bytes} B");
        }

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

    /// <summary>
    /// 論理ピクセルを物理ピクセルへ換算する。
    /// </summary>
    /// <remarks>
    /// <c>AppWindow.Resize</c> と <c>Move</c> は**物理ピクセル**を取る。
    /// 設定の <c>window.width</c> などは実効の大きさを意図した値なので、そのまま渡すと
    /// 200% 環境で半分の大きさになる。
    /// </remarks>
    public static int ScaleForWindow(IntPtr windowHandle, int logicalPixels) =>
        (int)Math.Round(logicalPixels * (GetDpiForWindow(windowHandle) / 96.0));

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>
    /// 行末に出す番号。<c>Alt+1</c>〜<c>Alt+5</c> に対応する。
    /// </summary>
    /// <param name="itemIndex">一覧での位置（0 起点）。</param>
    /// <returns>上位 5 行は <c>"1"</c>〜<c>"5"</c>。6 行目以降は空文字。</returns>
    /// <remarks>
    /// 押せるキーが無い位置に番号を振ると、操作と表示が食い違う。列は全行に確保するが、
    /// 文字は上位 5 行にだけ出す。
    /// </remarks>
    public static string PositionLabel(int itemIndex) =>
        itemIndex >= 0 && itemIndex < KeyRouter.MaxOpenPosition
            ? (itemIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : string.Empty;

    /// <summary>
    /// スクリーンリーダーへ読ませる文字列。「表示名、最終アクセス日時、パス、番号」。
    /// </summary>
    /// <param name="item">対象の行。</param>
    /// <param name="itemIndex">一覧での位置（0 起点）。</param>
    /// <remarks>
    /// 読み上げの順序は画面の並びに合わせる。番号は行末にあるので最後に読ませる。
    /// 上位 5 行にだけ含める。含めないと <c>Alt+1</c>〜<c>Alt+5</c> を画面を見ずに使えない。
    /// </remarks>
    public static string AutomationName(SearchResultItem item, int itemIndex)
    {
        ArgumentNullException.ThrowIfNull(item);

        var position = PositionLabel(itemIndex);
        var body = $"{item.DisplayName}、{LastUsedText(item.LastUsedAt)}、{ParentPath(item.TargetPath)}";

        return position.Length == 0 ? body : $"{body}、{position}";
    }

    /// <summary>
    /// <see cref="IconBitmap"/> を <see cref="WriteableBitmap"/> にする。
    /// </summary>
    /// <remarks>
    /// <c>HICON</c> は <see cref="IconProvider"/> の外へ出ない。ここで扱うのは
    /// マネージド配列だけなので、ハンドルの解放責務が発生しない。
    /// </remarks>
    public static WriteableBitmap ToWriteableBitmap(IconBitmap icon)
    {
        ArgumentNullException.ThrowIfNull(icon);

        var bitmap = new WriteableBitmap(icon.Width, icon.Height);
        using var stream = bitmap.PixelBuffer.AsStream();
        stream.Write(icon.Bgra, 0, icon.Bgra.Length);

        return bitmap;
    }

    /// <summary>
    /// アプリのアイコン（<c>assets/spellbook.ico</c>）を画面表示用に読む。読めなければ <c>null</c>。
    /// </summary>
    /// <param name="icoPath">`.ico` のパス。</param>
    /// <param name="logicalSize">表示する大きさ（論理ピクセル）。</param>
    /// <param name="rasterizationScale">表示先の倍率（100% なら 1.0）。<c>XamlRoot.RasterizationScale</c> の値。</param>
    /// <remarks>
    /// <para>
    /// <c>BitmapImage</c> に `.ico` をそのまま読ませると先頭フレーム（この `.ico` では 16×16）
    /// が使われ、引き伸ばされてぼやける。PNG フレームを取り出して渡す。
    /// </para>
    /// <para>
    /// **フレームは表示倍率に合う寸法を選ぶ**。`.ico` は寸法ごとに描き分けてあり
    /// （v19）、100% / 125% / 150% / 200% で 48 px の表示にちょうど合う 48 / 60 / 72 / 96 px が入っている。
    /// 一致すれば縮小が起きないのでにじまない。一致が無い倍率（175% など）では、
    /// それより大きいうちで最小のものを縮める。
    /// </para>
    /// <para>
    /// **<c>DecodePixelWidth</c> などの読み込み寸法は指定しない。**表示する大きさは XAML の
    /// <c>Width</c> / <c>Height</c> が決める。<c>DecodePixelType.Logical</c> と 48 を渡すと、
    /// 倍率にかかわらず 48 px へ縮めて読み込まれ、引き伸ばされてぼやける（実測）。
    /// </para>
    /// </remarks>
    [SupportedOSPlatform("windows10.0.10240.0")]
    public static BitmapImage? LoadApplicationIcon(string icoPath, int logicalSize, double rasterizationScale)
    {
        try
        {
            if (!File.Exists(icoPath))
            {
                return null;
            }

            // 選んだフレームを元の寸法のまま読み込む。寸法を指定すると縮めてから引き伸ばされる。
            var image = new BitmapImage();

            var frame = SelectPngFrame(File.ReadAllBytes(icoPath), PhysicalIconSize(logicalSize, rasterizationScale));
            if (frame is null)
            {
                // PNG フレームを持たない `.ico` に差し替えられた場合。ぼやけても表示は行う。
                image.UriSource = new Uri(icoPath);
                return image;
            }

            // AsStreamForWrite が返す Stream を破棄すると、包んでいる
            // InMemoryRandomAccessStream ごと閉じてしまう。閉じずに使い切る。
            var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var writer = stream.AsStreamForWrite();
            writer.Write(frame, 0, frame.Length);
            writer.Flush();

            stream.Seek(0);
            image.SetSource(stream);

            return image;
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or StackOverflowException))
        {
            // アイコンが読めなくても起動は妨げない。呼び出し側は非表示にする。
            // 飾りのために画面ごと落とさないよう、ここで広く受け止める。
            return null;
        }
    }

    /// <summary>
    /// 論理ピクセルの大きさを、表示倍率のもとで実際に描く寸法（物理ピクセル）へ換算する。
    /// </summary>
    /// <remarks>
    /// 端数は切り上げる（足りないフレームを引き伸ばすより、大きいほうを縮めるほうがましなため）。
    /// 掛け算の誤差で 60.0000001 のようになって 1 つ上の寸法を選ばないよう、小数 3 桁で丸めてから切り上げる。
    /// 倍率が取れなかったとき（0 以下・非数）は 100% とみなす。
    /// </remarks>
    internal static int PhysicalIconSize(int logicalSize, double rasterizationScale)
    {
        var scale = double.IsFinite(rasterizationScale) && rasterizationScale > 0 ? rasterizationScale : 1.0;
        return (int)Math.Ceiling(Math.Round(logicalSize * scale, 3));
    }

    /// <summary>
    /// 高さの中央に置くときの上の余白（論理ピクセル）。**物理ピクセルの整数に揃える**。
    /// </summary>
    /// <remarks>
    /// 半端が出たら上へ寄せる。入れ物のほうが低ければ 0。倍率が取れなかったときは 100% とみなす。
    /// </remarks>
    internal static double CenteredOffset(double containerHeight, double contentHeight, double rasterizationScale)
    {
        var scale = double.IsFinite(rasterizationScale) && rasterizationScale > 0 ? rasterizationScale : 1.0;
        return Math.Max(0, Math.Floor(Math.Round((containerHeight - contentHeight) / 2 * scale, 3)) / scale);
    }

    /// <summary>ウィンドウの表示倍率（100% なら 1.0）。取れなければ 0。</summary>
    /// <remarks><c>XamlRoot</c> がまだ無い（表示前の）ときに使う。</remarks>
    public static double ScaleOfWindow(IntPtr windowHandle) => GetDpiForWindow(windowHandle) / 96.0;

    /// <summary>
    /// `.ico` から表示に使う PNG フレームを 1 つ選ぶ。PNG フレームが無ければ <c>null</c>。
    /// </summary>
    /// <param name="ico">`.ico` の中身。</param>
    /// <param name="preferredSize">実際に描く寸法（物理ピクセル）。<see cref="PhysicalIconSize"/> で求める。</param>
    /// <remarks>
    /// <paramref name="preferredSize"/> 以上のうち最小のものを選ぶ。無ければ最大のものを使う。
    /// 以前は倍率にかかわらず 96 px 以上を選んでいた。
    /// </remarks>
    internal static byte[]? SelectPngFrame(byte[] ico, int preferredSize)
    {
        // ICONDIR: 予約 2 + 種別 2 + 枚数 2。以降 ICONDIRENTRY が 16 バイトずつ並ぶ。
        if (ico.Length < 6 || BitConverter.ToUInt16(ico, 2) != 1)
        {
            return null;
        }

        var count = BitConverter.ToUInt16(ico, 4);
        byte[]? best = null;
        var bestWidth = 0;

        for (var i = 0; i < count; i++)
        {
            var entry = 6 + (i * 16);
            if (entry + 16 > ico.Length)
            {
                break;
            }

            // 幅・高さは 1 バイト。0 は 256 を意味する。
            var width = ico[entry] == 0 ? 256 : ico[entry];
            var size = (int)BitConverter.ToUInt32(ico, entry + 8);
            var offset = (int)BitConverter.ToUInt32(ico, entry + 12);

            if (size <= 8 || offset < 0 || offset + size > ico.Length)
            {
                continue;
            }

            // PNG フレームだけを対象にする（先頭 8 バイトのシグネチャで判定）。
            if (ico[offset] != 0x89 || ico[offset + 1] != 'P' || ico[offset + 2] != 'N' || ico[offset + 3] != 'G')
            {
                continue;
            }

            if (best is null || IsBetter(width, bestWidth, preferredSize))
            {
                best = ico[offset..(offset + size)];
                bestWidth = width;
            }
        }

        return best;

        // 希望より大きいものを優先し、その中では小さいほうを選ぶ。
        static bool IsBetter(int candidate, int current, int preferred) =>
            (candidate >= preferred, current >= preferred) switch
            {
                (true, true) => candidate < current,
                (true, false) => true,
                (false, true) => false,
                (false, false) => candidate > current,
            };
    }
}
