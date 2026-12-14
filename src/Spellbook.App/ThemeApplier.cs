using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Spellbook.Core.Settings;
using Windows.UI;

namespace Spellbook.App;

/// <summary>
/// 設定のテーマをウィンドウへ当てる。
/// </summary>
/// <remarks>
/// <para>
/// **土台は <c>Content</c> の <c>RequestedTheme</c>。**タイトルバーは
/// <see cref="WindowChrome"/> が <c>ActualThemeChanged</c> で追ってくる。
/// </para>
/// <para>
/// **追加のテーマ（TokyoNight など）は、土台の上に色を差し替える**。
/// <c>Content</c> の <c>Resources.ThemeDictionaries</c> に、WinUI の部品が引く筆の鍵
/// （<c>TextFillColorPrimaryBrush</c> など）を同じ名前で置く。資源の引き当ては
/// 要素から上へ辿るので、ウィンドウの中の部品はすべてこちらを先に見る
/// （WinUI の「軽量スタイル」と同じ仕組み）。
/// </para>
/// <para>
/// **差し替えた後は土台を一度反対へ振って戻す。**<c>ThemeResource</c> は配色が変わったときにしか
/// 引き直されないので、土台が同じテーマ同士（TokyoNight ダーク → GitHub ダーク）で
/// 色だけ替えても画面に出ない。
/// </para>
/// <para>
/// **ハイコントラストでは色を差し替えない。**システムの配色をそのまま使う。
/// </para>
/// <para>
/// **トレイアイコンには当てない**。あちらが見るのは Windows の
/// タスクバーの色で、アプリの配色とは別物。
/// </para>
/// </remarks>
internal static class ThemeApplier
{
    /// <summary>ウィンドウごとに、いま当たっている色。<see cref="WindowChrome"/> が読む。</summary>
    private static readonly ConditionalWeakTable<Window, ThemePalette> Palettes = new();

    /// <summary>色を差し替えた後に呼ぶ。部品ごとの上書き（検索欄など）を持つ画面が受ける。</summary>
    public static event Action<Window, ThemePalette?>? PaletteApplied;

    /// <summary>色の差し替えに失敗し、Windows の配色へ落とした。<c>App</c> がログへ残す。</summary>
    public static event Action<AppTheme, Exception>? ApplyFailed;

    /// <summary>1 つのウィンドウへ当てる。まだ中身が入っていなければ何もしない。</summary>
    public static void Apply(Window? window, AppTheme theme)
    {
        if (window?.Content is not FrameworkElement root)
        {
            return;
        }

        var palette = IsHighContrast() ? null : ThemeCatalog.Get(theme).Palette;
        var target = palette is null ? ToElementTheme(theme) : palette.IsDark ? ElementTheme.Dark : ElementTheme.Light;

        root.Resources.ThemeDictionaries.Clear();
        Palettes.Remove(window);

        if (palette is not null)
        {
            try
            {
                // ダークの鍵は "Dark" と "Default" の両方で引かれる。どちらにも置く。
                // **辞書は鍵ごとに作る。**同じ実体を 2 か所へ入れると XAML が例外を投げ、
                // 起動のたびに落ちる（TokyoNight ダークで実際に落ちた。ダークのテーマだけが
                // 2 か所へ入れていた）。
                if (palette.IsDark)
                {
                    root.Resources.ThemeDictionaries["Dark"] = BuildDictionary(palette);
                    root.Resources.ThemeDictionaries["Default"] = BuildDictionary(palette);
                }
                else
                {
                    root.Resources.ThemeDictionaries["Light"] = BuildDictionary(palette);
                }

                Palettes.Add(window, palette);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException)
            {
                // **テーマで起動できなくなるのは最悪の壊れ方。**差し替えを諦めて Windows の配色で出す。
                ApplyFailed?.Invoke(theme, ex);
                root.Resources.ThemeDictionaries.Clear();
                palette = null;
                target = ToElementTheme(AppTheme.System);
            }
        }

        // 部品ごとの上書きを先に差し替えさせる。下の引き直しで一緒に反映される。
        PaletteApplied?.Invoke(window, palette);

        // 引き直させる。同じ土台のままでは ThemeResource が古い色を持ち続ける。
        root.RequestedTheme = root.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        root.RequestedTheme = target;
    }

    /// <summary>いま当たっている色。Windows の配色のままなら <c>null</c>。</summary>
    public static ThemePalette? PaletteOf(Window window) =>
        Palettes.TryGetValue(window, out var palette) ? palette : null;

    internal static ElementTheme ToElementTheme(AppTheme theme) => theme switch
    {
        AppTheme.Light => ElementTheme.Light,
        AppTheme.Dark => ElementTheme.Dark,
        _ => ThemeCatalog.Get(theme).Palette is { } palette
            ? palette.IsDark ? ElementTheme.Dark : ElementTheme.Light
            : ElementTheme.Default,
    };

    /// <summary><c>#RRGGBB</c> を色にする。</summary>
    public static Color ToColor(string hex)
    {
        var value = Convert.ToUInt32(hex.TrimStart('#'), 16);
        return Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    private static bool IsHighContrast()
    {
        try
        {
            return new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 部品が引く筆を、テーマの役割の色で作る。
    /// </summary>
    /// <remarks>
    /// 鍵は WinUI の既定の資源の名前。**画面で使っている鍵**（XAML の <c>ThemeResource</c>）と、
    /// 使っている部品（入力欄・一覧・ボタン・プルダウン・チェックボックス・メニュー）の既定の
    /// テンプレートが引く鍵を挙げている。ここに無い鍵は土台（Windows ライト / ダーク）の色のまま出る。
    /// </remarks>
    private static ResourceDictionary BuildDictionary(ThemePalette p)
    {
        var d = new ResourceDictionary();

        void Brush(string color, params string[] keys)
        {
            foreach (var key in keys)
            {
                d[key] = new SolidColorBrush(ToColor(color));
            }
        }

        Brush(p.Background,
            "ApplicationPageBackgroundThemeBrush",
            "SolidBackgroundFillColorBaseBrush",
            "SolidBackgroundFillColorSecondaryBrush");

        Brush(p.Surface,
            "SolidBackgroundFillColorTertiaryBrush",
            "SolidBackgroundFillColorQuarternaryBrush",
            "CardBackgroundFillColorDefaultBrush",
            "CardBackgroundFillColorSecondaryBrush",
            "LayerFillColorDefaultBrush",
            "MenuFlyoutPresenterBackground",
            "ComboBoxDropDownBackground",
            "FlyoutPresenterBackground",
            "ContentDialogBackground",
            "InfoBarInformationalSeverityBackgroundBrush");

        Brush(p.Input,
            "ControlFillColorDefaultBrush",
            "ControlFillColorInputActiveBrush",
            "TextControlBackground",
            "TextControlBackgroundPointerOver",
            "TextControlBackgroundFocused",
            "ComboBoxBackground",
            "ButtonBackground",
            "CheckBoxCheckBackgroundFillUnchecked");

        Brush(p.Hover,
            "ControlFillColorSecondaryBrush",
            "SubtleFillColorSecondaryBrush",
            "ListViewItemBackgroundPointerOver",
            "MenuFlyoutItemBackgroundPointerOver",
            "ComboBoxBackgroundPointerOver",
            "ComboBoxItemBackgroundPointerOver",
            "ButtonBackgroundPointerOver",
            "CheckBoxCheckBackgroundFillUncheckedPointerOver");

        Brush(p.Selection,
            "ControlFillColorTertiaryBrush",
            "SubtleFillColorTertiaryBrush",
            "ListViewItemBackgroundPressed",
            "ListViewItemBackgroundSelected",
            "ListViewItemBackgroundSelectedPointerOver",
            "ListViewItemBackgroundSelectedPressed",
            "MenuFlyoutItemBackgroundPressed",
            "ComboBoxItemBackgroundSelected",
            "ComboBoxItemBackgroundSelectedPointerOver",
            "ComboBoxItemBackgroundPressed",
            "ButtonBackgroundPressed");

        Brush(p.Stroke,
            "CardStrokeColorDefaultBrush",
            "DividerStrokeColorDefaultBrush",
            "ControlStrokeColorDefaultBrush",
            "SurfaceStrokeColorDefaultBrush",
            "TextControlBorderBrush",
            "TextControlBorderBrushPointerOver",
            "ComboBoxBorderBrush",
            "ButtonBorderBrush",
            "MenuFlyoutPresenterBorderBrush",
            "CheckBoxCheckBackgroundStrokeUnchecked");

        Brush(p.Text,
            "TextFillColorPrimaryBrush",
            "DefaultTextForegroundThemeBrush",
            "TextControlForeground",
            "TextControlForegroundPointerOver",
            "TextControlForegroundFocused",
            "ListViewItemForeground",
            "ListViewItemForegroundPointerOver",
            "ListViewItemForegroundSelected",
            "MenuFlyoutItemForeground",
            "MenuFlyoutSubItemForeground",
            "ComboBoxForeground",
            "ComboBoxItemForeground",
            "ButtonForeground",
            "CheckBoxForegroundUnchecked",
            "CheckBoxForegroundChecked",
            "RadioButtonForeground");

        Brush(p.TextSecondary,
            "TextFillColorSecondaryBrush",
            "ComboBoxPlaceHolderForeground");

        Brush(p.TextTertiary,
            "TextFillColorTertiaryBrush",
            "TextFillColorDisabledBrush",
            "TextControlPlaceholderForeground");

        Brush(p.Accent,
            "AccentFillColorDefaultBrush",
            "AccentFillColorSecondaryBrush",
            "AccentFillColorTertiaryBrush",
            "AccentTextFillColorPrimaryBrush",
            "TextControlBorderBrushFocused",
            "ListViewItemSelectionIndicatorBrush",
            "ComboBoxItemPillFillBrush",
            "ProgressBarForeground",
            "CheckBoxCheckBackgroundFillChecked",
            "CheckBoxCheckBackgroundStrokeChecked",
            "RadioButtonOuterEllipseCheckedFill",
            "RadioButtonOuterEllipseCheckedStroke",
            "ToggleSwitchFillOn");

        Brush(p.OnAccent,
            "TextOnAccentFillColorPrimaryBrush",
            "CheckBoxCheckGlyphForegroundChecked",
            "RadioButtonCheckGlyphFill");

        d["TextControlSelectionHighlightColor"] = new SolidColorBrush(ToColor(p.TextSelection));

        return d;
    }
}
