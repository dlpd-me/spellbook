using Spellbook.Core.Settings;
using Spellbook.Platform.Windows.HotKeys;

namespace Spellbook.App;

/// <summary>
/// 設定の表記（Core）と <c>RegisterHotKey</c> の引数（Platform）を橋渡しする。
/// </summary>
/// <remarks>
/// Core は Windows API を知らず、Platform は設定ファイルの表記を知らない。
/// 両方を知ってよいのは App だけなので、変換はここに置く。
/// </remarks>
public static class HotKeyConversion
{
    /// <summary>設定の文字列をグローバルホットキーの割り当てへ変換する。</summary>
    public static bool TryParseGlobal(string? text, out HotKeyBinding binding)
    {
        binding = default;

        if (!HotKeyText.TryParse(text, out var gesture))
        {
            return false;
        }

        binding = new HotKeyBinding(ToHotKeyModifiers(gesture.Modifiers), gesture.VirtualKey);
        return binding.IsAssignableAsGlobal();
    }

    /// <summary>割り当てを設定の表記へ戻す。</summary>
    public static string Format(HotKeyBinding binding) =>
        HotKeyText.Format(new KeyGesture(ToKeyModifiers(binding.Modifiers), binding.VirtualKey));

    private static HotKeyModifiers ToHotKeyModifiers(KeyModifiers modifiers)
    {
        var result = HotKeyModifiers.None;

        if (modifiers.HasFlag(KeyModifiers.Control))
        {
            result |= HotKeyModifiers.Control;
        }

        if (modifiers.HasFlag(KeyModifiers.Alt))
        {
            result |= HotKeyModifiers.Alt;
        }

        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            result |= HotKeyModifiers.Shift;
        }

        if (modifiers.HasFlag(KeyModifiers.Win))
        {
            result |= HotKeyModifiers.Win;
        }

        return result;
    }

    private static KeyModifiers ToKeyModifiers(HotKeyModifiers modifiers)
    {
        var result = KeyModifiers.None;

        if (modifiers.HasFlag(HotKeyModifiers.Control))
        {
            result |= KeyModifiers.Control;
        }

        if (modifiers.HasFlag(HotKeyModifiers.Alt))
        {
            result |= KeyModifiers.Alt;
        }

        if (modifiers.HasFlag(HotKeyModifiers.Shift))
        {
            result |= KeyModifiers.Shift;
        }

        if (modifiers.HasFlag(HotKeyModifiers.Win))
        {
            result |= KeyModifiers.Win;
        }

        return result;
    }
}
