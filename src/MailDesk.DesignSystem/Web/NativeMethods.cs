using System.Runtime.InteropServices;

namespace MailDesk.DesignSystem.Web;

internal static partial class NativeMethods
{
    [LibraryImport("user32.dll")]
    public static partial short GetKeyState(int virtualKey);
}
