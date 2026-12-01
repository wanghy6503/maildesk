using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace MailDesk.Presentation.Commands;

/// <summary>
/// 一次按鍵：一個按鍵加上同時按住的修飾鍵。文字形式是修飾鍵依 Ctrl、Alt、Shift 的順序加上按鍵名稱，
/// 以加號連接，例如 <c>Ctrl+Shift+P</c>、<c>Shift+3</c>、<c>Ctrl+.</c>；同一個文字形式也是顯示給使用者的文字。
/// </summary>
public readonly record struct KeyChord(KeyModifiers Modifiers, CommandKey Key)
{
    private const string ControlName = "Ctrl";
    private const string AltName = "Alt";
    private const string ShiftName = "Shift";

    private static readonly FrozenDictionary<CommandKey, string> Names = CreateNames();

    private static readonly FrozenDictionary<string, CommandKey> KeysByName =
        Names.ToFrozenDictionary(pair => pair.Value, pair => pair.Key, StringComparer.OrdinalIgnoreCase);

    public KeyChord(CommandKey key)
        : this(KeyModifiers.None, key)
    {
    }

    /// <summary>含有 Ctrl 或 Alt。只加 Shift 的按鍵不算，因為它在文字輸入中仍然是在打字。</summary>
    public bool HasControlOrAlt => (Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0;

    public static KeyChord Parse(string text) =>
        TryParse(text, out KeyChord chord) ? chord : throw new FormatException($"'{text}' is not a valid key chord.");

    /// <summary>修飾鍵與按鍵名稱不分大小寫；同一個修飾鍵出現兩次、缺少按鍵或按鍵名稱無法辨識時失敗。</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out KeyChord chord)
    {
        chord = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string[] parts = text.Trim().Split('+');
        KeyModifiers modifiers = KeyModifiers.None;
        foreach (string part in parts[..^1])
        {
            KeyModifiers modifier = part.ToUpperInvariant() switch
            {
                "CTRL" => KeyModifiers.Control,
                "ALT" => KeyModifiers.Alt,
                "SHIFT" => KeyModifiers.Shift,
                _ => KeyModifiers.None,
            };
            if (modifier == KeyModifiers.None || (modifiers & modifier) != 0)
            {
                return false;
            }

            modifiers |= modifier;
        }

        if (!KeysByName.TryGetValue(parts[^1], out CommandKey key))
        {
            return false;
        }

        chord = new KeyChord(modifiers, key);
        return true;
    }

    public override string ToString()
    {
        string name = Names.TryGetValue(Key, out string? keyName) ? keyName : Key.ToString();
        return string.Concat(
            (Modifiers & KeyModifiers.Control) != 0 ? ControlName + "+" : string.Empty,
            (Modifiers & KeyModifiers.Alt) != 0 ? AltName + "+" : string.Empty,
            (Modifiers & KeyModifiers.Shift) != 0 ? ShiftName + "+" : string.Empty,
            name);
    }

    private static FrozenDictionary<CommandKey, string> CreateNames()
    {
        Dictionary<CommandKey, string> names = new()
        {
            [CommandKey.Up] = "Up",
            [CommandKey.Down] = "Down",
            [CommandKey.Left] = "Left",
            [CommandKey.Right] = "Right",
            [CommandKey.Enter] = "Enter",
            [CommandKey.Escape] = "Esc",
            [CommandKey.Tab] = "Tab",
            [CommandKey.Space] = "Space",
            [CommandKey.Backspace] = "Backspace",
            [CommandKey.Delete] = "Delete",
            [CommandKey.Insert] = "Insert",
            [CommandKey.Home] = "Home",
            [CommandKey.End] = "End",
            [CommandKey.PageUp] = "PageUp",
            [CommandKey.PageDown] = "PageDown",
            [CommandKey.Slash] = "/",
            [CommandKey.Period] = ".",
            [CommandKey.Comma] = ",",
            [CommandKey.Semicolon] = ";",
            [CommandKey.Quote] = "'",
            [CommandKey.OpenBracket] = "[",
            [CommandKey.CloseBracket] = "]",
            [CommandKey.Backslash] = "\\",
            [CommandKey.Backquote] = "`",
            [CommandKey.Minus] = "-",
            [CommandKey.Equal] = "=",
        };
        for (int offset = 0; offset <= CommandKey.Z - CommandKey.A; offset++)
        {
            names[CommandKey.A + offset] = new string((char)('A' + offset), 1);
        }

        for (int digit = 0; digit <= 9; digit++)
        {
            names[CommandKey.Digit0 + digit] = digit.ToString(CultureInfo.InvariantCulture);
        }

        for (int number = 1; number <= 12; number++)
        {
            names[CommandKey.F1 + (number - 1)] = "F" + number.ToString(CultureInfo.InvariantCulture);
        }

        return names.ToFrozenDictionary();
    }
}
