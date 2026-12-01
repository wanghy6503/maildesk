namespace MailDesk.Presentation.Commands;

/// <summary>一次按鍵與按下時的焦點狀態，由視窗的按鍵事件轉換而來。</summary>
/// <param name="Chord">按鍵與修飾鍵。</param>
/// <param name="FocusScope">鍵盤焦點所在的作用域：焦點在某個區域內時是該區域，否則是視窗。</param>
/// <param name="IsTextInput">鍵盤焦點在文字輸入控制項。</param>
/// <param name="IsComposing">輸入法正在組字。</param>
/// <param name="IsModalOverlayOpen">有強制回應的覆蓋介面開啟中：對話框、命令面板或快捷鍵速查。</param>
public readonly record struct KeyInput(KeyChord Chord, CommandScope FocusScope, bool IsTextInput = false, bool IsComposing = false, bool IsModalOverlayOpen = false);

public enum KeyResolutionKind
{
    /// <summary>沒有對應的綁定，或按鍵屬於輸入法與文字輸入控制項；按鍵交回給控制項。</summary>
    Unhandled,

    /// <summary>找到綁定且命令已執行。</summary>
    Executed,

    /// <summary>找到綁定但命令不可用：按鍵視為已處理，原因以短暫通知顯示。</summary>
    Unavailable,

    /// <summary>按鍵是某個序列的開頭，正在等待第二個按鍵。按鍵視為已處理。</summary>
    AwaitingNextKey,
}

public readonly record struct KeyResolution(KeyResolutionKind Kind, string? CommandId = null, string? Reason = null)
{
    public static KeyResolution Unhandled => new(KeyResolutionKind.Unhandled);

    public static KeyResolution AwaitingNextKey => new(KeyResolutionKind.AwaitingNextKey);

    /// <summary>按鍵已被命令系統處理，不應再交給控制項。</summary>
    public bool IsHandled => Kind != KeyResolutionKind.Unhandled;
}

/// <summary>
/// 把按鍵解析成命令。依序：輸入法組字時不解析；焦點在文字輸入控制項時把打字與編輯用的按鍵交給控制項；
/// 強制回應的覆蓋介面開啟期間只解析取消用的命令；
/// 由焦點所在的作用域往外尋找綁定，第一個找到的綁定決定命令；序列的第一個按鍵等待第二個按鍵；找不到時交還。
/// 「單鍵快捷鍵」關閉時停用的綁定已經不在目前的綁定中。
/// </summary>
public sealed class ShortcutResolver(ShortcutService shortcuts, CommandDispatcher commands, TimeProvider time)
{
    /// <summary>序列的第一個按鍵之後等待第二個按鍵的最長時間。</summary>
    public static readonly TimeSpan SequenceTimeout = TimeSpan.FromSeconds(1.5);

    private KeyChord? _pendingFirst;
    private long _pendingSince;

    public KeyResolution Resolve(KeyInput input)
    {
        // 等待中的序列只對下一個按鍵有效：不論這個按鍵最後如何處理，等待都結束
        KeyChord? pendingFirst = TakePendingFirst();
        if (input.IsComposing || (input.IsTextInput && IsReservedForTextInput(input.Chord)))
        {
            return KeyResolution.Unhandled;
        }

        Keymap keymap = shortcuts.Keymap;
        IReadOnlyList<CommandScope> chain = input.FocusScope.Chain();
        if (input.IsModalOverlayOpen)
        {
            // 覆蓋介面背後的工作區不能收到命令：使用者看不到它，也無法預期按鍵會作用在哪裡。
            // 只有取消用的命令例外，否則覆蓋介面無法用鍵盤關閉
            Shortcut pressed = new(input.Chord);
            return chain.Any(scope => keymap.FindCommand(scope, pressed) == CommandIds.Escape) ? Run(CommandIds.Escape) : KeyResolution.Unhandled;
        }

        if (pendingFirst is { } first)
        {
            Shortcut sequence = new(first, input.Chord);
            foreach (CommandScope scope in chain)
            {
                if (keymap.FindCommand(scope, sequence) is { } commandId)
                {
                    return Run(commandId);
                }
            }

            // 第二個按鍵不符合任何序列：序列取消，這個按鍵當作新的第一個按鍵重新解析
        }

        Shortcut single = new(input.Chord);
        foreach (CommandScope scope in chain)
        {
            if (keymap.FindCommand(scope, single) is { } commandId)
            {
                return Run(commandId);
            }

            if (keymap.StartsSequence(scope, input.Chord))
            {
                _pendingFirst = input.Chord;
                _pendingSince = time.GetTimestamp();
                return KeyResolution.AwaitingNextKey;
            }
        }

        return KeyResolution.Unhandled;
    }

    /// <summary>
    /// 焦點在文字輸入控制項時交給控制項的按鍵：不含 Ctrl 與 Alt 的按鍵（只加 Shift 也算），但 F1 到 F12 與 Esc 除外；
    /// 以及 Ctrl 加 A、C、X、V、Z、Y、方向鍵、Home、End、Backspace、Delete 這些編輯用的組合與它們加上 Shift 的形式。
    /// </summary>
    public static bool IsReservedForTextInput(KeyChord chord)
    {
        if (!chord.HasControlOrAlt)
        {
            return chord.Key is not (CommandKey.Escape or (>= CommandKey.F1 and <= CommandKey.F12));
        }

        return (chord.Modifiers & KeyModifiers.Alt) == 0
            && chord.Key is CommandKey.A or CommandKey.C or CommandKey.X or CommandKey.V or CommandKey.Z or CommandKey.Y
                or CommandKey.Left or CommandKey.Right or CommandKey.Up or CommandKey.Down
                or CommandKey.Home or CommandKey.End or CommandKey.Backspace or CommandKey.Delete;
    }

    private KeyChord? TakePendingFirst()
    {
        KeyChord? pending = _pendingFirst;
        _pendingFirst = null;
        return pending is { } first && time.GetElapsedTime(_pendingSince) <= SequenceTimeout ? first : null;
    }

    private KeyResolution Run(string commandId)
    {
        CommandAvailability availability = commands.Execute(commandId);
        return availability.IsAvailable
            ? new KeyResolution(KeyResolutionKind.Executed, commandId)
            : new KeyResolution(KeyResolutionKind.Unavailable, commandId, availability.Reason);
    }
}
