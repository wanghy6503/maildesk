using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MailDesk.WebView.Tests.WebRegion;

/// <summary>
/// 把按鍵訊息直接投遞給測試視窗中瀏覽器自己的子視窗。訊息只送到這一個視窗，
/// 不是系統層級的輸入模擬，不會送到使用者正在使用的其他程式，也不需要取得前景。
/// 修飾鍵的狀態不會因此改變，所以只用來送不帶修飾鍵的按鍵。
/// </summary>
internal static partial class BrowserWindowKeys
{
    private const int KeyDownMessage = 0x0100;
    private const int KeyUpMessage = 0x0101;
    private const uint VirtualKeyToScanCode = 0;

    public static IReadOnlyList<string> DescendantClasses(Window window)
    {
        List<string> classes = [];
        EnumChildWindows(new WindowInteropHelper(window).Handle, (child, _) =>
        {
            classes.Add(ClassName(child));
            return true;
        }, 0);
        return classes;
    }

    public static nint Find(Window window, string className)
    {
        nint found = 0;
        EnumChildWindows(new WindowInteropHelper(window).Handle, (child, _) =>
        {
            if (ClassName(child) == className)
            {
                found = child;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

    public static void Press(nint target, int virtualKey)
    {
        nint scan = (nint)MapVirtualKeyW((uint)virtualKey, VirtualKeyToScanCode);
        PostMessageW(target, KeyDownMessage, virtualKey, 1 | (scan << 16));
        PostMessageW(target, KeyUpMessage, virtualKey, 1 | (scan << 16) | (1 << 30) | unchecked((nint)0x80000000u));
    }

    /// <summary>暫時在這條執行緒的按鍵狀態表中標記修飾鍵為按下；處置即還原。</summary>
    public static IDisposable HoldModifiers(params int[] virtualKeys)
    {
        byte[] original = new byte[256];
        GetKeyboardState(original);
        byte[] held = (byte[])original.Clone();
        foreach (int key in virtualKeys)
        {
            held[key] = 0x80;
        }

        SetKeyboardState(held);
        return new Restore(() => SetKeyboardState(original));
    }

    public static bool IsForeground(Window window) => GetForegroundWindow() == new WindowInteropHelper(window).Handle;

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetKeyboardState([Out] byte[] state);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetKeyboardState([In] byte[] state);

    private static string ClassName(nint window)
    {
        char[] buffer = new char[256];
        int length = GetClassNameW(window, buffer, buffer.Length);
        return new string(buffer, 0, length);
    }

    private delegate bool EnumWindowsCallback(nint window, nint parameter);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumChildWindows(nint parent, EnumWindowsCallback callback, nint parameter);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassNameW(nint window, [Out] char[] className, int maxCount);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, int message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial uint MapVirtualKeyW(uint code, uint mapType);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();
}
