using System.Drawing;
using System.Runtime.InteropServices;

namespace MailDesk.E2E.Tests.Harness;

/// <summary>
/// 真正的滑鼠輸入。事件送到系統的輸入佇列，會移動使用者的游標並落到游標下的視窗：
/// 每送出一個事件之前都確認受測視窗在前景、而且目標點在受測視窗之內，不是就立刻停止，
/// 一次點擊也不會落到別的程式。按下之後一定在同一個呼叫中放開，不留下按住的按鍵。
/// </summary>
internal static partial class MouseInput
{
    private const uint InputMouse = 0;
    private const uint MouseMove = 0x0001;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseAbsolute = 0x8000;
    private const uint MouseVirtualDesk = 0x4000;
    private const int VirtualScreenLeft = 76;
    private const int VirtualScreenTop = 77;
    private const int VirtualScreenWidth = 78;
    private const int VirtualScreenHeight = 79;
    private const uint RootAncestor = 2;

    /// <summary>移動游標到一點，分段移動，讓視窗收到中間的移動事件（懸停與拖曳靠這些事件）。</summary>
    public static void MoveTo(nint window, Point target, int steps = 8)
    {
        Require(window, target);
        GetCursorPos(out NativePoint start);
        for (int step = 1; step <= steps; step++)
        {
            var point = new Point(
                start.X + ((target.X - start.X) * step / steps),
                start.Y + ((target.Y - start.Y) * step / steps));
            Send(Move(point));
            Thread.Sleep(15);
        }
    }

    /// <summary>
    /// 在一點按下左鍵，執行 <paramref name="whilePressed"/>，然後在當時游標所在的位置放開。
    /// <paramref name="whilePressed"/> 擲出例外時仍然放開左鍵，再把例外往外傳。
    /// </summary>
    public static void Press(nint window, Point at, Action whilePressed)
    {
        MoveTo(window, at);
        Require(window, at);
        Send(Button(MouseLeftDown));
        try
        {
            whilePressed();
        }
        finally
        {
            Send(Button(MouseLeftUp));
        }
    }

    /// <summary>在一點按一下左鍵。</summary>
    public static void Click(nint window, Point at) => Press(window, at, () => Thread.Sleep(50));

    /// <summary>
    /// 按住左鍵從一點拖到另一點，在目的地停留後執行 <paramref name="whileOver"/>（拖曳仍在進行），然後放開；
    /// 移動超過系統的拖曳門檻才會開始拖曳。
    /// </summary>
    public static void Drag(nint window, Point from, Point to, TimeSpan hover, Action? whileOver = null) =>
        Press(window, from, () =>
        {
            // 先小幅移動越過拖曳門檻，讓拖曳開始，再移到目的地
            MoveTo(window, new Point(from.X + 12, from.Y + 12), steps: 4);
            MoveTo(window, to, steps: 20);
            Thread.Sleep(hover);
            whileOver?.Invoke();
            MoveTo(window, new Point(to.X + 2, to.Y), steps: 1);
            Require(window, to);
        });

    public static Point Center(Rectangle bounds) => new(bounds.Left + (bounds.Width / 2), bounds.Top + (bounds.Height / 2));

    private static void Require(nint window, Point target)
    {
        if (!KeyboardInput.IsForeground(window))
        {
            throw new ForegroundLostException(
                $"The window under test (0x{window:X}) is no longer in the foreground; no mouse event was sent.");
        }

        nint under = GetAncestor(WindowFromPoint(new NativePoint { X = target.X, Y = target.Y }), RootAncestor);
        if (under != window)
        {
            throw new ForegroundLostException(
                $"The point ({target.X}, {target.Y}) is not inside the window under test (0x{window:X}); no mouse event was sent.");
        }
    }

    private static Input Move(Point point)
    {
        int left = GetSystemMetrics(VirtualScreenLeft);
        int top = GetSystemMetrics(VirtualScreenTop);
        int width = Math.Max(2, GetSystemMetrics(VirtualScreenWidth));
        int height = Math.Max(2, GetSystemMetrics(VirtualScreenHeight));
        return new Input
        {
            Type = InputMouse,
            Mouse = new MouseData
            {
                X = (int)Math.Round((point.X - left) * 65535.0 / (width - 1)),
                Y = (int)Math.Round((point.Y - top) * 65535.0 / (height - 1)),
                Flags = MouseMove | MouseAbsolute | MouseVirtualDesk,
            },
        };
    }

    private static Input Button(uint flags) => new() { Type = InputMouse, Mouse = new MouseData { Flags = flags } };

    private static void Send(Input input)
    {
        Input[] inputs = [input];
        uint sent = SendInput(1, inputs, Marshal.SizeOf<Input>());
        if (sent != 1)
        {
            throw new ForegroundLostException("The system did not accept the mouse event.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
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

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseData Mouse;

        // 聯合的大小由最大的成員決定，鍵盤的結構也要宣告，送出的結構大小才與系統的一致
        [FieldOffset(0)]
        public KeyboardData Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;

        public MouseData Mouse
        {
            get => Union.Mouse;
            set => Union = new InputUnion { Mouse = value };
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint SendInput(uint count, [In] Input[] inputs, int size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out NativePoint point);

    [LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(NativePoint point);

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint window, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);
}
