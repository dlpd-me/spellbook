using System.Collections.Immutable;
using System.Text;

namespace Spellbook.Core.Settings;

/// <summary>ショートカットの修飾キー。</summary>
[Flags]
public enum KeyModifiers
{
    None = 0,
    Control = 1,
    Alt = 2,
    Shift = 4,
    Win = 8,
}

/// <summary>解析済みのショートカット。</summary>
/// <param name="Modifiers">修飾キー。</param>
/// <param name="VirtualKey">仮想キーコード。</param>
public readonly record struct KeyGesture(KeyModifiers Modifiers, uint VirtualKey)
{
    public bool HasModifier => Modifiers != KeyModifiers.None;
}

/// <summary>
/// ショートカットの文字列表記。
/// </summary>
/// <remarks>
/// <c>{修飾キー}+{キー}</c> を <c>+</c> 区切りで表し、修飾キーは
/// <c>Ctrl</c> / <c>Alt</c> / <c>Shift</c> / <c>Win</c> の順に並べる。
/// キー名は <c>VirtualKey</c> 列挙名に準拠し、記号キーは <c>Comma</c> / <c>Period</c> と綴る。
/// </remarks>
public static class HotKeyText
{
    private const string ControlName = "Ctrl";
    private const string AltName = "Alt";
    private const string ShiftName = "Shift";
    private const string WinName = "Win";

    /// <summary>キー名 → 仮想キーコード。</summary>
    private static readonly ImmutableDictionary<string, uint> NameToKey = BuildNameToKey();

    private static readonly ImmutableDictionary<uint, string> KeyToName =
        NameToKey.ToImmutableDictionary(p => p.Value, p => p.Key);

    private static ImmutableDictionary<string, uint> BuildNameToKey()
    {
        var builder = ImmutableDictionary.CreateBuilder<string, uint>(StringComparer.OrdinalIgnoreCase);

        builder.Add("Back", 0x08);
        builder.Add("Tab", 0x09);
        builder.Add("Enter", 0x0D);
        builder.Add("Escape", 0x1B);
        builder.Add("Space", 0x20);
        builder.Add("PageUp", 0x21);
        builder.Add("PageDown", 0x22);
        builder.Add("End", 0x23);
        builder.Add("Home", 0x24);
        builder.Add("Left", 0x25);
        builder.Add("Up", 0x26);
        builder.Add("Right", 0x27);
        builder.Add("Down", 0x28);
        builder.Add("Insert", 0x2D);
        builder.Add("Delete", 0x2E);

        for (var i = 0; i <= 9; i++)
        {
            builder.Add($"Number{i}", (uint)(0x30 + i));

            // テンキー。Alt+1〜5は上段とテンキーの両方を受けるため、
            // 予約キーの判定（ReservedGestures）を文字列からも通せるようにする。
            builder.Add($"NumberPad{i}", (uint)(0x60 + i));
        }

        for (var c = 'A'; c <= 'Z'; c++)
        {
            builder.Add(c.ToString(), c);
        }

        for (var i = 1; i <= 12; i++)
        {
            builder.Add($"F{i}", (uint)(0x6F + i));
        }

        // 記号キー。VirtualKey 列挙には無いため、設定ファイルの綴りで定義する。
        builder.Add("Comma", 0xBC);
        builder.Add("Period", 0xBE);
        builder.Add("Semicolon", 0xBA);
        builder.Add("Plus", 0xBB);
        builder.Add("Minus", 0xBD);
        builder.Add("Slash", 0xBF);

        return builder.ToImmutable();
    }

    /// <summary>文字列を解析する。解析できなければ <c>false</c>。</summary>
    public static bool TryParse(string? text, out KeyGesture gesture)
    {
        gesture = default;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var modifiers = KeyModifiers.None;
        var keyName = (string?)null;

        foreach (var part in parts)
        {
            switch (part)
            {
                case var _ when part.Equals(ControlName, StringComparison.OrdinalIgnoreCase):
                    modifiers |= KeyModifiers.Control;
                    break;
                case var _ when part.Equals(AltName, StringComparison.OrdinalIgnoreCase):
                    modifiers |= KeyModifiers.Alt;
                    break;
                case var _ when part.Equals(ShiftName, StringComparison.OrdinalIgnoreCase):
                    modifiers |= KeyModifiers.Shift;
                    break;
                case var _ when part.Equals(WinName, StringComparison.OrdinalIgnoreCase):
                    modifiers |= KeyModifiers.Win;
                    break;
                default:
                    if (keyName is not null)
                    {
                        // キーが 2 つ以上は不正。
                        return false;
                    }

                    keyName = part;
                    break;
            }
        }

        if (keyName is null || !NameToKey.TryGetValue(keyName, out var virtualKey))
        {
            return false;
        }

        gesture = new KeyGesture(modifiers, virtualKey);
        return true;
    }

    /// <summary>ショートカットを文字列にする。修飾キーの順序は固定。</summary>
    public static string Format(KeyGesture gesture)
    {
        var builder = new StringBuilder();

        if (gesture.Modifiers.HasFlag(KeyModifiers.Control))
        {
            builder.Append(ControlName).Append('+');
        }

        if (gesture.Modifiers.HasFlag(KeyModifiers.Alt))
        {
            builder.Append(AltName).Append('+');
        }

        if (gesture.Modifiers.HasFlag(KeyModifiers.Shift))
        {
            builder.Append(ShiftName).Append('+');
        }

        if (gesture.Modifiers.HasFlag(KeyModifiers.Win))
        {
            builder.Append(WinName).Append('+');
        }

        builder.Append(KeyToName.TryGetValue(gesture.VirtualKey, out var name)
            ? name
            : $"0x{gesture.VirtualKey:X2}");

        return builder.ToString();
    }

    /// <summary>
    /// アプリ内ショートカットとして割当可能か。
    /// </summary>
    /// <remarks>
    /// 修飾キー必須。ただし <c>Enter</c> / <c>Escape</c> / ファンクションキーは修飾キーなしで可。
    /// 単独の文字・数字・記号キーは検索欄の入力と衝突するため不可。
    /// </remarks>
    public static bool IsAssignableInApp(KeyGesture gesture)
    {
        if (gesture.VirtualKey == 0)
        {
            return false;
        }

        if (gesture.HasModifier)
        {
            return true;
        }

        return IsEnterEscapeOrFunctionKey(gesture.VirtualKey);
    }

    private static bool IsEnterEscapeOrFunctionKey(uint virtualKey) =>
        virtualKey is 0x0D or 0x1B || virtualKey is >= 0x70 and <= 0x7B;

    /// <summary>変更できないキー操作。これらと重複する割当は認めない。</summary>
    /// <remarks>
    /// <c>Alt+1</c>〜<c>Alt+5</c>（上から N 番目を開く）は上段の数字とテンキーの
    /// 両方を受けるため、両方を並べる。片方だけだと、もう片方へ別の操作を割り当てられてしまう。
    /// </remarks>
    public static ImmutableArray<KeyGesture> ReservedGestures { get; } =
    [
        new(KeyModifiers.None, 0x26), // Up
        new(KeyModifiers.None, 0x28), // Down
        new(KeyModifiers.None, 0x09), // Tab
        new(KeyModifiers.Alt, 0x73),  // Alt+F4
        new(KeyModifiers.Alt, 0x31),  // Alt+1
        new(KeyModifiers.Alt, 0x32),  // Alt+2
        new(KeyModifiers.Alt, 0x33),  // Alt+3
        new(KeyModifiers.Alt, 0x34),  // Alt+4
        new(KeyModifiers.Alt, 0x35),  // Alt+5
        new(KeyModifiers.Alt, 0x61),  // Alt+NumPad1
        new(KeyModifiers.Alt, 0x62),  // Alt+NumPad2
        new(KeyModifiers.Alt, 0x63),  // Alt+NumPad3
        new(KeyModifiers.Alt, 0x64),  // Alt+NumPad4
        new(KeyModifiers.Alt, 0x65),  // Alt+NumPad5
    ];

    /// <summary>変更不可の操作と重複していないか。</summary>
    public static bool ConflictsWithReserved(KeyGesture gesture) =>
        ReservedGestures.Contains(gesture);
}
