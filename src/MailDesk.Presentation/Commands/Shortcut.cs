using System.Diagnostics.CodeAnalysis;

namespace MailDesk.Presentation.Commands;

/// <summary>
/// 一個綁定的按鍵：單一按鍵，或依序按下的兩個按鍵。文字形式以空白分隔兩個按鍵，例如 <c>G I</c>。
/// </summary>
public readonly record struct Shortcut(KeyChord First, KeyChord? Second)
{
    public Shortcut(KeyChord first)
        : this(first, null)
    {
    }

    public bool IsSequence => Second.HasValue;

    public IEnumerable<KeyChord> Chords => Second is { } second ? [First, second] : [First];

    public static Shortcut Parse(string text) =>
        TryParse(text, out Shortcut shortcut) ? shortcut : throw new FormatException($"'{text}' is not a valid shortcut.");

    public static bool TryParse([NotNullWhen(true)] string? text, out Shortcut shortcut)
    {
        shortcut = default;
        string[] parts = (text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 2 || !KeyChord.TryParse(parts[0], out KeyChord first))
        {
            return false;
        }

        if (parts.Length == 1)
        {
            shortcut = new Shortcut(first);
            return true;
        }

        if (!KeyChord.TryParse(parts[1], out KeyChord second))
        {
            return false;
        }

        shortcut = new Shortcut(first, second);
        return true;
    }

    public override string ToString() => Second is { } second ? First.ToString() + " " + second.ToString() : First.ToString();
}
