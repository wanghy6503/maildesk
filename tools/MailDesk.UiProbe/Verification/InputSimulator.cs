using System.Windows;
using System.Windows.Interop;

namespace MailDesk.UiProbe.Verification;

/// <summary>
/// 以作業系統層級的輸入模擬真實的鍵盤與滑鼠操作。模擬輸入會送到前景視窗，
/// 因此每次送出前都確認前景視窗是受測視窗，否則拒絕送出，以免按鍵落到使用者正在用的其他程式。
/// </summary>
internal sealed class InputSimulator(Window window)
{
    public const byte Tab = 0x09;
    public const byte Shift = 0x10;
    public const byte Control = 0x11;
    public const byte F6 = 0x75;

    private readonly nint _handle = new WindowInteropHelper(window).Handle;

    public bool IsForeground => NativeMethods.GetForegroundWindow() == _handle;

    /// <summary>
    /// 目前的前景視窗是不是受測視窗。只回報這一點：其他應用程式的任何資訊都不讀取也不記錄。
    /// </summary>
    public string DescribeForeground() => IsForeground ? "probe main window" : "another application";

    /// <summary>
    /// 把受測視窗帶到前景。系統只允許擁有輸入焦點的執行緒切換前景視窗，
    /// 所以先暫時掛到目前前景視窗的輸入佇列再切換，過程不送出任何按鍵。
    /// </summary>
    public async Task<bool> BringToForegroundAsync()
    {
        if (!IsForeground)
        {
            uint foregroundThread = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
            uint currentThread = NativeMethods.GetCurrentThreadId();
            NativeMethods.AttachThreadInput(currentThread, foregroundThread, true);
            NativeMethods.SetForegroundWindow(_handle);
            NativeMethods.BringWindowToTop(_handle);
            NativeMethods.AttachThreadInput(currentThread, foregroundThread, false);
            window.Activate();
            await Task.Delay(250);
        }

        return IsForeground;
    }

    public async Task PressAsync(byte key, byte? modifier = null)
    {
        EnsureForeground();

        if (modifier is { } held)
        {
            NativeMethods.KeyboardEvent(held, 0, 0, 0);
        }

        NativeMethods.KeyboardEvent(key, 0, 0, 0);
        NativeMethods.KeyboardEvent(key, 0, NativeMethods.KeyUp, 0);

        if (modifier is { } released)
        {
            NativeMethods.KeyboardEvent(released, 0, NativeMethods.KeyUp, 0);
        }

        await Task.Delay(250);
    }

    /// <summary>
    /// 逐字送出文字。以字元而非按鍵送出，結果不受使用者目前的輸入法狀態影響；
    /// 若以按鍵送出，中文輸入法啟用時字母會被當成注音組字。
    /// </summary>
    public async Task TypeAsync(string text)
    {
        foreach (char character in text)
        {
            EnsureForeground();
            NativeMethods.KeyboardInput[] inputs =
            [
                new() { Type = NativeMethods.InputKeyboard, Scan = character, Flags = NativeMethods.KeyUnicode },
                new() { Type = NativeMethods.InputKeyboard, Scan = character, Flags = NativeMethods.KeyUnicode | NativeMethods.KeyUp },
            ];
            _ = NativeMethods.SendInput((uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.KeyboardInput>());
            await Task.Delay(40);
        }

        await Task.Delay(200);
    }

    public async Task ClickAsync(int screenX, int screenY)
    {
        EnsureForeground();

        NativeMethods.SetCursorPos(screenX, screenY);
        await Task.Delay(120);
        NativeMethods.MouseEvent(NativeMethods.MouseLeftDown, 0, 0, 0, 0);
        NativeMethods.MouseEvent(NativeMethods.MouseLeftUp, 0, 0, 0, 0);
        await Task.Delay(300);
    }

    public async Task WheelAsync(int screenX, int screenY, int notches)
    {
        EnsureForeground();

        NativeMethods.SetCursorPos(screenX, screenY);
        await Task.Delay(120);
        NativeMethods.MouseEvent(NativeMethods.MouseWheel, 0, 0, notches * 120, 0);
        await Task.Delay(600);
    }

    private void EnsureForeground()
    {
        if (!IsForeground)
        {
            throw new InvalidOperationException("The probe window is not the foreground window; simulated input was not sent.");
        }
    }
}
