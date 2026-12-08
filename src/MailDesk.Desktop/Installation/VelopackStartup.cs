using Velopack;

namespace MailDesk.Desktop.Installation;

/// <summary>
/// 安裝與更新的掛鉤。必須是 <c>Main</c> 的第一件事：安裝、更新與解除安裝都以掛鉤的參數啟動這個執行檔，
/// 處理完就結束程序，不會走到解析啟動參數與單一執行個體。
/// </summary>
/// <remarks>
/// <para>
/// 掛鉤在有時間限制的背景程序中執行，所以裡面不顯示視窗、不等待使用者，也不做可能很慢的事。
/// </para>
/// <para>
/// 安裝與更新之後不寫入任何系統註冊：預設郵件程式與開機啟動維持使用者在設定中心的選擇，
/// 更新後執行檔路徑的變化由應用程式啟動時既有的路徑更新處理。解除安裝則移除全部的註冊。
/// </para>
/// </remarks>
internal static class VelopackStartup
{
    /// <summary>
    /// 執行掛鉤的處理。這個程序是被安裝工具叫起來處理掛鉤時，這個方法不會傳回（處理完即結束程序）；
    /// 一般啟動時直接傳回。
    /// </summary>
    public static void Run(string[] args)
    {
        VelopackApp.Build()
            .SetArgs(args)

            // 更新只在使用者按下「下載並重新啟動」之後才套用，不在啟動時自己套用
            .SetAutoApplyOnStartup(false)
            .OnBeforeUninstallFastCallback(_ => UninstallCleanup.RunForCurrentUser())
            .Run();
    }
}
