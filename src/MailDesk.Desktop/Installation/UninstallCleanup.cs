using MailDesk.Desktop.Integration;
using MailDesk.Infrastructure.Profiles;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Desktop.Installation;

/// <summary>
/// 解除安裝時的清除：移除 MailDesk 在這位使用者的系統中所做的全部註冊，與 <c>--unregister</c> 走同一組註冊的移除。
/// 設定檔目錄不在清除範圍內：使用者的郵件、草稿與待寄保留，要不要刪除由使用者自己決定。
/// </summary>
/// <remarks>
/// 由封裝框架在有時間限制的背景程序中呼叫：不顯示任何視窗、不等待使用者，一項失敗不影響其他項目。
/// </remarks>
public static class UninstallCleanup
{
    /// <summary>
    /// 移除所有的系統註冊。
    /// </summary>
    /// <param name="registry">要清除的登錄；測試指向自己的根位置。</param>
    /// <param name="identity">註冊所屬的身分（執行檔路徑與設定檔）。</param>
    /// <param name="failed">一項無法移除時呼叫；掛鉤中沒有日誌，由呼叫端決定如何記錄。</param>
    /// <returns>全部成功時為 <see langword="true"/>。</returns>
    public static bool Run(IUserRegistry registry, AppIdentity identity, Action<ISystemRegistration, Exception> failed)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(failed);
        return SystemRegistrations.RemoveAll(SystemRegistrations.All(registry, identity, NullLoggerFactory.Instance), failed);
    }

    /// <summary>
    /// 以目前使用者的登錄與預設設定檔的身分清除；解除安裝的掛鉤呼叫這一個。
    /// 失敗只寫到標準錯誤：掛鉤沒有視窗也沒有日誌。
    /// </summary>
    internal static bool RunForCurrentUser()
    {
        ProfileLayout profile = ProfileLayout.Resolve(null);
        return Run(
            WindowsUserRegistry.ForProcess(),
            AppIdentity.ForCurrentProcess(profile),
            (registration, exception) =>
                Console.Error.WriteLine($"MailDesk: the {registration.Name} registration could not be removed: {exception.GetType().Name}"));
    }
}
