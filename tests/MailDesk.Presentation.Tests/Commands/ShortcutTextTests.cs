using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

public sealed class ShortcutTextTests
{
    [Theory]
    [InlineData("Ctrl+Shift+P", KeyModifiers.Control | KeyModifiers.Shift, CommandKey.P)]
    [InlineData("Shift+3", KeyModifiers.Shift, CommandKey.Digit3)]
    [InlineData("Ctrl+.", KeyModifiers.Control, CommandKey.Period)]
    [InlineData("Ctrl+,", KeyModifiers.Control, CommandKey.Comma)]
    [InlineData("Ctrl+/", KeyModifiers.Control, CommandKey.Slash)]
    [InlineData("Shift+/", KeyModifiers.Shift, CommandKey.Slash)]
    [InlineData("/", KeyModifiers.None, CommandKey.Slash)]
    [InlineData("Alt+F1", KeyModifiers.Alt, CommandKey.F1)]
    [InlineData("Alt+Left", KeyModifiers.Alt, CommandKey.Left)]
    [InlineData("Ctrl+Space", KeyModifiers.Control, CommandKey.Space)]
    [InlineData("Esc", KeyModifiers.None, CommandKey.Escape)]
    [InlineData("PageDown", KeyModifiers.None, CommandKey.PageDown)]
    public void Chord_text_is_parsed_into_modifiers_and_key(string text, KeyModifiers modifiers, CommandKey key)
    {
        Assert.Equal(new KeyChord(modifiers, key), KeyChord.Parse(text));
    }

    [Theory]
    [InlineData("ctrl+shift+p", "Ctrl+Shift+P")]
    [InlineData("Shift+Ctrl+P", "Ctrl+Shift+P")]
    [InlineData("  Alt+1 ", "Alt+1")]
    [InlineData("esc", "Esc")]
    public void Parsing_ignores_case_and_modifier_order_and_formatting_is_canonical(string text, string canonical)
    {
        Assert.Equal(canonical, KeyChord.Parse(text).ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl++")]
    [InlineData("+A")]
    [InlineData("Ctrl+Ctrl+A")]
    [InlineData("Win+A")]
    [InlineData("Ctrl+Shift")]
    [InlineData("F13")]
    [InlineData("Plus")]
    public void Invalid_chord_text_is_rejected(string text)
    {
        Assert.False(KeyChord.TryParse(text, out _));
    }

    [Theory]
    [InlineData("G I")]
    [InlineData("Ctrl+K Ctrl+C")]
    [InlineData("Ctrl+Shift+P")]
    public void Shortcut_text_round_trips(string text)
    {
        Shortcut shortcut = Shortcut.Parse(text);

        Assert.Equal(text, shortcut.ToString());
        Assert.Equal(shortcut, Shortcut.Parse(shortcut.ToString()));
    }

    [Fact]
    public void Two_keys_separated_by_a_space_form_a_sequence()
    {
        Shortcut shortcut = Shortcut.Parse("G I");

        Assert.True(shortcut.IsSequence);
        Assert.Equal(new KeyChord(CommandKey.G), shortcut.First);
        Assert.Equal(new KeyChord(CommandKey.I), shortcut.Second);
    }

    [Theory]
    [InlineData("G I T")]
    [InlineData("G Ctrl+")]
    [InlineData("")]
    public void Sequences_longer_than_two_keys_or_with_invalid_keys_are_rejected(string text)
    {
        Assert.False(Shortcut.TryParse(text, out _));
    }

    [Fact]
    public void Every_key_with_every_modifier_combination_round_trips_through_its_text()
    {
        KeyModifiers[] modifierSets =
        [
            KeyModifiers.None,
            KeyModifiers.Control,
            KeyModifiers.Alt,
            KeyModifiers.Shift,
            KeyModifiers.Control | KeyModifiers.Alt,
            KeyModifiers.Control | KeyModifiers.Shift,
            KeyModifiers.Alt | KeyModifiers.Shift,
            KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift,
        ];
        foreach (CommandKey key in Enum.GetValues<CommandKey>().Where(key => key != CommandKey.None))
        {
            foreach (KeyModifiers modifiers in modifierSets)
            {
                KeyChord chord = new(modifiers, key);

                Assert.True(KeyChord.TryParse(chord.ToString(), out KeyChord parsed), chord.ToString());
                Assert.Equal(chord, parsed);
            }
        }
    }
}
