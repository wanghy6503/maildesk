using System.Runtime.InteropServices;

namespace MailDesk.Desktop.Startup;

internal static partial class NativeMethods
{
    /// <summary>代表「任何行程」的特殊行程識別碼。</summary>
    public const uint AnyProcess = 0xFFFFFFFF;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AllowSetForegroundWindow(uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(nint window);
}
