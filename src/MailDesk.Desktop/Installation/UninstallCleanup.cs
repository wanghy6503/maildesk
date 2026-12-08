using System.Text.RegularExpressions;
using MailDesk.Desktop.Integration;
using MailDesk.Desktop.Notifications;
using MailDesk.Desktop.Startup;
using MailDesk.Infrastructure.Profiles;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Desktop.Installation;

/// <summary>
/// 解除安裝時的清除：移除 MailDesk 在這位使用者的系統中所做的全部註冊。以指定的身分走與 <c>--unregister</c> 相同的移除，
/// 另外移除以 <c>--profile</c> 用過的其他設定檔留下的開機啟動項目與通知的應用程式識別：解除安裝之後沒有程式可以再移除它們。
/// 設定檔目錄不在清除範圍內：使用者的郵件、草稿與待寄保留，要不要刪除由使用者自己決定。
/// </summary>
/// <remarks>
/// 由封裝框架在有時間限制的背景程序中呼叫：不顯示任何視窗、不等待使用者，一項失敗不影響其他項目。
/// 其他設定檔的項目只能從名稱辨識（設定檔路徑的雜湊無法還原成路徑），所以只移除完全符合 MailDesk 名稱格式的項目，
/// 同一個鍵中其他程式的項目不受影響。
/// </remarks>
public static partial class UninstallCleanup
{
    /// <summary>
    /// 移除所有的系統註冊，包含其他設定檔的開機啟動項目與通知的應用程式識別。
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
        return SystemRegistrations.RemoveAll(
            [
                .. SystemRegistrations.All(registry, identity, NullLoggerFactory.Instance),
                new OtherProfileRegistrations("startup on login of other profiles", () => RemoveOtherProfileStartupEntries(registry)),
                new OtherProfileRegistrations("notification app identities of other profiles", () => RemoveOtherProfileAppIdentities(registry)),
            ],
            failed);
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

    /// <summary>開機啟動的值中，非預設設定檔的名稱：產品名稱加上括號中設定檔雜湊的前 8 個大寫十六進位字元。</summary>
    private static void RemoveOtherProfileStartupEntries(IUserRegistry registry)
    {
        foreach (string name in registry.GetValueNames(StartupOnLoginRegistration.RunKey).Where(value => OtherProfileStartupValue().IsMatch(value)))
        {
            registry.DeleteValue(StartupOnLoginRegistration.RunKey, name);
        }
    }

    /// <summary>通知的應用程式識別中，非預設設定檔的鍵：預設的識別碼加上 <c>.P</c> 與設定檔雜湊的前 16 個大寫十六進位字元。</summary>
    private static void RemoveOtherProfileAppIdentities(IUserRegistry registry)
    {
        foreach (string name in registry.GetSubKeyNames(AppUserModelRegistration.KeyPrefix).Where(key => OtherProfileAppUserModelId().IsMatch(key)))
        {
            registry.DeleteTree(AppUserModelRegistration.KeyPrefix + name);
        }
    }

    [GeneratedRegex(@"^MailDesk \([0-9A-F]{8}\)\z", RegexOptions.CultureInvariant)]
    private static partial Regex OtherProfileStartupValue();

    [GeneratedRegex(@"^MailDesk\.Desktop\.P[0-9A-F]{16}\z", RegexOptions.CultureInvariant)]
    private static partial Regex OtherProfileAppUserModelId();

    /// <summary>其他設定檔的一類註冊；移除時列舉登錄中符合格式的項目逐一刪除。</summary>
    private sealed class OtherProfileRegistrations(string name, Action remove) : ISystemRegistration
    {
        public string Name => name;

        public void Remove() => remove();
    }
}
