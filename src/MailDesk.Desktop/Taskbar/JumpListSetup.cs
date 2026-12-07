using System.Windows;
using System.Windows.Shell;
using MailDesk.Desktop.Integration;
using MailDesk.Presentation.Tray;

namespace MailDesk.Desktop.Taskbar;

/// <summary>工作列按鈕的跳躍清單：只有「新郵件」一項。</summary>
internal static class JumpListSetup
{
    /// <summary>
    /// 設定跳躍清單。項目執行目前的執行檔加上 <c>--compose</c>；非預設的設定檔另外帶上設定檔參數，
    /// 從跳躍清單開出來的新信因此屬於同一個設定檔。系統的「最近」與「常用」不顯示：MailDesk 不以檔案開啟文件。
    /// </summary>
    public static void Apply(Application application, AppIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(identity);
        var compose = new JumpTask
        {
            Title = TrayStrings.Get("JumpListNewMessage"),
            Description = TrayStrings.Get("JumpListNewMessageDescription"),
            ApplicationPath = identity.ExecutablePath,
            IconResourcePath = identity.ExecutablePath,
            Arguments = RegisteredCommandLine.Join(["--compose", .. identity.ProfileArguments]),
        };

        var list = new JumpList([compose], false, false);
        JumpList.SetJumpList(application, list);
    }
}
