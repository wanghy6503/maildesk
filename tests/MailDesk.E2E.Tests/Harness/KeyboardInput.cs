using System.Runtime.InteropServices;

namespace MailDesk.E2E.Tests.Harness;

/// <summary>受測視窗不在前景，因此按鍵沒有送出。測試據此把結果標為無法驗證，而不是通過。</summary>
internal sealed class ForegroundLostException(string message) : Exception(message);

/// <summary>
/// 真正的鍵盤輸入。按鍵送到系統的輸入佇列，因此會進到當時的前景視窗：
/// 每送出一個按鍵之前都確認前景視窗就是受測視窗，不是就立刻停止，一個按鍵也不會落到別的程式。
/// </summary>
internal static partial class KeyboardInput
{
    public const ushort F2 = 0x71;
    public const ushort F6 = 0x75;
    public const ushort Delete = 0x2E;
    public const ushort Escape = 0x1B;
    public const ushort Tab = 0x09;
    public const ushort Down = 0x28;
    public const ushort Up = 0x26;
    public const ushort Enter = 0x0D;
    public const ushort Shift = 0x10;
    public const ushort Control = 0x11;
    public const ushort Apps = 0x5D;
    public const ushort E = 0x45;
    public const ushort V = 0x56;
    public const ushort Z = 0x5A;

    private const uint InputKeyboard = 1;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint KeyEventUnicode = 0x0004;

    /// <summary>
    /// 試著把受測視窗帶到前景。系統的前景鎖定可能拒絕這個要求（例如使用者正在操作其他程式），
    /// 此時回傳 false，呼叫端應該把測試標為無法驗證。
    /// </summary>
    public static bool TryBringToForeground(nint window, TimeSpan timeout)
    {
        SetForegroundWindow(window);
        return Wait.UntilTrue(() => IsForeground(window), timeout);
    }

    public static bool IsForeground(nint window) => GetForegroundWindow() == window;

    /// <summary>送出一次按下與放開；送出前確認前景視窗仍然是受測視窗。</summary>
    public static void Press(nint window, ushort virtualKey)
    {
        if (!IsForeground(window))
        {
            throw new ForegroundLostException(
                $"The window under test (0x{window:X}) is no longer in the foreground; no key was sent.");
        }

        Input[] inputs =
        [
            new() { Type = InputKeyboard, Keyboard = new KeyboardData { VirtualKey = virtualKey } },
            new() { Type = InputKeyboard, Keyboard = new KeyboardData { VirtualKey = virtualKey, Flags = KeyEventKeyUp } },
        ];

        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent != inputs.Length)
        {
            throw new ForegroundLostException($"Only {sent} of {inputs.Length} key events were accepted by the system.");
        }

        // 讓應用程式處理這個按鍵並完成版面與焦點的變化
        Thread.Sleep(250);
    }

    /// <summary>
    /// 送出一個組合鍵：依序按下所有按鍵，再反序放開（例如 Ctrl、Shift、V）。送出前確認前景視窗仍然是受測視窗。
    /// </summary>
    public static void PressChord(nint window, params ushort[] virtualKeys)
    {
        RequireForeground(window);
        Input[] inputs =
        [
            .. virtualKeys.Select(key => new Input { Type = InputKeyboard, Keyboard = new KeyboardData { VirtualKey = key } }),
            .. virtualKeys.Reverse().Select(key => new Input { Type = InputKeyboard, Keyboard = new KeyboardData { VirtualKey = key, Flags = KeyEventKeyUp } }),
        ];
        Send(inputs);
    }

    /// <summary>
    /// 以 Unicode 字元事件輸入文字：不經過鍵盤配置與輸入法，使用者啟用中的注音輸入法不會攔截它。
    /// 送出前確認前景視窗仍然是受測視窗。
    /// </summary>
    public static void TypeText(nint window, string text)
    {
        RequireForeground(window);
        Input[] inputs =
        [
            .. text.SelectMany(character => new[]
            {
                new Input { Type = InputKeyboard, Keyboard = new KeyboardData { ScanCode = character, Flags = KeyEventUnicode } },
                new Input { Type = InputKeyboard, Keyboard = new KeyboardData { ScanCode = character, Flags = KeyEventUnicode | KeyEventKeyUp } },
            }),
        ];
        Send(inputs);
    }

    private static void RequireForeground(nint window)
    {
        if (!IsForeground(window))
        {
            throw new ForegroundLostException(
                $"The window under test (0x{window:X}) is no longer in the foreground; no key was sent.");
        }
    }

    private static void Send(Input[] inputs)
    {
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent != inputs.Length)
        {
            throw new ForegroundLostException($"Only {sent} of {inputs.Length} key events were accepted by the system.");
        }

        Thread.Sleep(250);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardData
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public KeyboardData Keyboard;

        // 聯合的大小由最大的成員決定；滑鼠的結構比鍵盤大，必須一起宣告，否則送出的結構太小而被拒絕
        [FieldOffset(0)]
        public MouseData Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData
    {
        public int X;
        public int Y;
        public uint Data;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;

        public KeyboardData Keyboard
        {
            get => Union.Keyboard;
            set => Union = new InputUnion { Keyboard = value };
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint SendInput(uint count, [In] Input[] inputs, int size);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);
}
