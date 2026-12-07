using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Notifications;

namespace MailDesk.Presentation.Maintenance;

/// <summary>
/// 資料夾窗格的逐帳號設定（收合的帳號）的清理者。資料夾窗格只在啟動時讀取一次這個區段，之後只在使用者展開或收合帳號時寫入，
/// 而且它重新載入帳號時已經忘記不存在的帳號，所以直接改寫區段不會被它覆蓋回去。
/// </summary>
public sealed class FolderPaneSettingsCleaner : IAccountSettingsCleaner
{
    private readonly ISettingsStore _settings;
    private readonly Lock _gate = new();

    public FolderPaneSettingsCleaner(ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <summary>移除不存在的帳號的收合狀態；沒有要移除的帳號時不寫入。</summary>
    public void RetainOnly(IReadOnlySet<AccountId> existingAccounts)
    {
        ArgumentNullException.ThrowIfNull(existingAccounts);
        lock (_gate)
        {
            FolderPanePreferences current = _settings.Read(FolderPanePreferences.SectionName, new FolderPanePreferences());
            IReadOnlyList<long> collapsed = current.CollapsedAccounts ?? [];
            if (collapsed.All(id => existingAccounts.Contains(new AccountId(id))))
            {
                return;
            }

            _settings.Write(FolderPanePreferences.SectionName, current with
            {
                CollapsedAccounts = [.. collapsed.Where(id => existingAccounts.Contains(new AccountId(id)))],
            });
        }
    }
}

/// <summary>新郵件通知的逐帳號開關的清理者：經由通知設定的擁有者服務移除不存在的帳號，其他帳號與全域的設定不變。</summary>
public sealed class NotificationSettingsCleaner : IAccountSettingsCleaner
{
    private readonly NotificationSettingsService _notifications;

    public NotificationSettingsCleaner(NotificationSettingsService notifications)
    {
        ArgumentNullException.ThrowIfNull(notifications);
        _notifications = notifications;
    }

    /// <summary>逐一忘記不存在的帳號；沒有要移除的帳號時不寫入、不引發變更。</summary>
    public void RetainOnly(IReadOnlySet<AccountId> existingAccounts)
    {
        ArgumentNullException.ThrowIfNull(existingAccounts);

        // 鍵在讀取時已經整理成帳號識別碼的十進位字串
        foreach (string key in _notifications.Current.Accounts.Keys.ToList())
        {
            var account = new AccountId(long.Parse(key, System.Globalization.CultureInfo.InvariantCulture));
            if (!existingAccounts.Contains(account))
            {
                _notifications.Forget(account);
            }
        }
    }
}
