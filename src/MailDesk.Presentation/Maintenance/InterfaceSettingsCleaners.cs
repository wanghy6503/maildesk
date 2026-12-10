using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Compose;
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

/// <summary>
/// 撰寫的預設寄件身分的清理者：保存的身分已不存在（帳號移除、別名刪除，或郵件資料庫重新建立）時清除這個偏好，
/// 否則之後新建立的身分沿用同一個識別碼時，新信會默默改用那個不相干的身分。撰寫的其他偏好不變。
/// </summary>
/// <remarks>
/// 撰寫的偏好沒有在記憶體中保留一份的擁有者（每次需要時讀取，設定中心是唯一的寫入者），所以直接以它的讀寫方法改寫區段。
/// 沒有設定預設身分，或身分仍然存在時不寫入，也不讀取身分。
/// </remarks>
public sealed class ComposeSettingsCleaner : IAccountSettingsCleaner
{
    private readonly ISettingsStore _settings;
    private readonly Func<IReadOnlyList<SendingIdentity>> _identities;
    private readonly Lock _gate = new();

    /// <param name="settings">設定檔。</param>
    /// <param name="identities">
    /// 所有帳號（包含停用中的）目前的寄件身分；讀取失敗時擲出例外（不可以傳回空的清單，否則會清除仍然有效的偏好）。
    /// </param>
    public ComposeSettingsCleaner(ISettingsStore settings, Func<IReadOnlyList<SendingIdentity>> identities)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(identities);
        _settings = settings;
        _identities = identities;
    }

    /// <summary>預設寄件身分不是 <paramref name="existingAccounts"/> 之中某個帳號的身分時清除它。</summary>
    public void RetainOnly(IReadOnlySet<AccountId> existingAccounts)
    {
        ArgumentNullException.ThrowIfNull(existingAccounts);
        lock (_gate)
        {
            ComposePreferences current = ComposePreferences.Read(_settings);
            if (current.DefaultIdentity is not { } identity
                || _identities().Any(candidate => candidate.Id.Value == identity && existingAccounts.Contains(candidate.Account)))
            {
                return;
            }

            ComposePreferences.Save(_settings, current with { DefaultIdentity = null });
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
