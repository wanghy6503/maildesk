using System.Windows.Input;
using MailDesk.Presentation.Commands;

namespace MailDesk.Desktop.Input;

/// <summary>把 WPF 的按鍵事件轉成命令系統的按鍵模型。</summary>
internal static class KeyChordConverter
{
    /// <summary>
    /// 事件實際代表的按鍵：按住 Alt 或按 F10 時 WPF 回報 <see cref="Key.System"/>，實際的按鍵在 <see cref="KeyEventArgs.SystemKey"/>；
    /// 輸入法處理中的按鍵在 <see cref="KeyEventArgs.ImeProcessedKey"/>；死鍵在 <see cref="KeyEventArgs.DeadCharProcessedKey"/>。
    /// </summary>
    public static Key ActualKey(KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey,
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.DeadCharProcessed => e.DeadCharProcessedKey,
        _ => e.Key,
    };

    /// <summary>
    /// 修飾鍵本身、按住 Windows 鍵的組合，以及快捷鍵不使用的按鍵回傳 <see langword="null"/>。數字與符號依實體按鍵對應，
    /// 不依它產生的字元：Shift 加 3 是 <c>Shift+3</c>，不論目前的配置會打出什麼字元。
    /// </summary>
    public static KeyChord? ToChord(Key key, ModifierKeys modifiers)
    {
        if ((modifiers & ModifierKeys.Windows) != 0 || ToCommandKey(key) is not { } commandKey)
        {
            return null;
        }

        KeyModifiers chordModifiers = KeyModifiers.None;
        if ((modifiers & ModifierKeys.Control) != 0)
        {
            chordModifiers |= KeyModifiers.Control;
        }

        if ((modifiers & ModifierKeys.Alt) != 0)
        {
            chordModifiers |= KeyModifiers.Alt;
        }

        if ((modifiers & ModifierKeys.Shift) != 0)
        {
            chordModifiers |= KeyModifiers.Shift;
        }

        return new KeyChord(chordModifiers, commandKey);
    }

    private static CommandKey? ToCommandKey(Key key) => key switch
    {
        >= Key.A and <= Key.Z => CommandKey.A + (key - Key.A),
        >= Key.D0 and <= Key.D9 => CommandKey.Digit0 + (key - Key.D0),
        >= Key.F1 and <= Key.F12 => CommandKey.F1 + (key - Key.F1),
        Key.Up => CommandKey.Up,
        Key.Down => CommandKey.Down,
        Key.Left => CommandKey.Left,
        Key.Right => CommandKey.Right,
        Key.Enter => CommandKey.Enter,
        Key.Escape => CommandKey.Escape,
        Key.Tab => CommandKey.Tab,
        Key.Space => CommandKey.Space,
        Key.Back => CommandKey.Backspace,
        Key.Delete => CommandKey.Delete,
        Key.Insert => CommandKey.Insert,
        Key.Home => CommandKey.Home,
        Key.End => CommandKey.End,
        Key.PageUp => CommandKey.PageUp,
        Key.PageDown => CommandKey.PageDown,
        Key.OemQuestion => CommandKey.Slash,
        Key.OemPeriod => CommandKey.Period,
        Key.OemComma => CommandKey.Comma,
        Key.OemSemicolon => CommandKey.Semicolon,
        Key.OemQuotes => CommandKey.Quote,
        Key.OemOpenBrackets => CommandKey.OpenBracket,
        Key.OemCloseBrackets => CommandKey.CloseBracket,
        Key.OemPipe => CommandKey.Backslash,
        Key.OemTilde => CommandKey.Backquote,
        Key.OemMinus => CommandKey.Minus,
        Key.OemPlus => CommandKey.Equal,
        _ => null,
    };
}
