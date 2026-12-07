using System.ComponentModel;
using System.Diagnostics;
using MailDesk.Infrastructure.Profiles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Desktop.Integration;

/// <summary>
/// MailDesk 在這位使用者的系統中所做的一項註冊（預設郵件程式、開機啟動、通知的應用程式識別）。
/// <c>--unregister</c> 與解除安裝經由 <see cref="SystemRegistrations.All"/> 列出全部並逐一移除。
/// </summary>
public interface ISystemRegistration
{
    /// <summary>記錄用的名稱（英文）。</summary>
    string Name { get; }

    /// <summary>刪除這項註冊在系統中的所有項目；沒有時不做任何事。登錄無法寫入時擲出例外。</summary>
    void Remove();
}

/// <summary>所有的系統註冊。新的註冊（開機啟動、通知的應用程式識別）加在 <see cref="All"/> 的清單中。</summary>
public static class SystemRegistrations
{
    /// <summary>以指定的登錄與身分建立所有的系統註冊。</summary>
    public static IReadOnlyList<ISystemRegistration> All(IUserRegistry registry, AppIdentity identity, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        return
        [
            new DefaultMailProgram(registry, identity, ShellLauncher.Open, loggerFactory.CreateLogger<DefaultMailProgram>()),
            new Startup.StartupOnLoginRegistration(registry, identity, loggerFactory.CreateLogger<Startup.StartupOnLoginRegistration>()),
            new Notifications.AppUserModelRegistration(registry, identity, loggerFactory.CreateLogger<Notifications.AppUserModelRegistration>()),
        ];
    }

    /// <summary>
    /// 逐一移除；一項失敗不影響其他項目。
    /// </summary>
    /// <param name="registrations">要移除的註冊。</param>
    /// <param name="failed">失敗的註冊與原因；呼叫端決定如何告知（例如寫到標準錯誤）。</param>
    /// <returns>全部成功時為 <see langword="true"/>。</returns>
    public static bool RemoveAll(IEnumerable<ISystemRegistration> registrations, Action<ISystemRegistration, Exception> failed)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        ArgumentNullException.ThrowIfNull(failed);
        bool succeeded = true;
        foreach (ISystemRegistration registration in registrations)
        {
            try
            {
                registration.Remove();
            }
#pragma warning disable CA1031 // 一項無法移除時繼續移除其他項目；失敗交給呼叫端說明
            catch (Exception exception)
#pragma warning restore CA1031
            {
                succeeded = false;
                failed(registration, exception);
            }
        }

        return succeeded;
    }

    /// <summary>
    /// <c>--unregister</c>：移除所有的系統註冊。在取得單一執行個體與建立設定檔目錄之前執行，不開啟視窗、不寫日誌；
    /// 失敗只寫到標準錯誤。
    /// </summary>
    /// <returns>全部成功時為 <see langword="true"/>。</returns>
    internal static bool Unregister(ProfileLayout profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        IReadOnlyList<ISystemRegistration> all = All(WindowsUserRegistry.ForProcess(), AppIdentity.ForCurrentProcess(profile), NullLoggerFactory.Instance);
        return RemoveAll(all, (registration, exception) =>
            Console.Error.WriteLine($"MailDesk: the {registration.Name} registration could not be removed: {exception.GetType().Name}"));
    }
}

/// <summary>以系統的關聯開啟網址（<c>ShellExecute</c>），不經命令列殼層，參數不會被殼層解讀。</summary>
internal static class ShellLauncher
{
    public static bool Open(string uri)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            return true;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
