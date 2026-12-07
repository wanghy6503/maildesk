using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Maintenance;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Maintenance;

/// <summary>介面層擁有的逐帳號設定的清理者：只移除不存在的帳號，其他帳號與全域的值不變，沒有要移除的項目時不寫入。</summary>
public sealed class InterfaceSettingsCleanerTests
{
    private static readonly AccountId A = new(1);
    private static readonly AccountId B = new(2);

    private readonly InMemorySettingsStore _settings = new();

    [Fact]
    public void The_folder_pane_forgets_the_collapse_state_of_removed_accounts_only()
    {
        _settings.Write(FolderPanePreferences.SectionName, new FolderPanePreferences { CollapsedAccounts = [A.Value, B.Value, 9] });
        var cleaner = new FolderPaneSettingsCleaner(_settings);

        cleaner.RetainOnly(new HashSet<AccountId> { B });

        Assert.Equal([B.Value], _settings.Read(FolderPanePreferences.SectionName, new FolderPanePreferences()).CollapsedAccounts);
        Assert.Equal(2, _settings.Writes[FolderPanePreferences.SectionName]);

        cleaner.RetainOnly(new HashSet<AccountId> { B });
        new FolderPaneSettingsCleaner(new InMemorySettingsStore()).RetainOnly(new HashSet<AccountId>());
        Assert.Equal(2, _settings.Writes[FolderPanePreferences.SectionName]);
    }

    [Fact]
    public void Notifications_forget_the_switch_of_removed_accounts_through_the_settings_service_and_keep_the_global_values()
    {
        var notifications = new NotificationSettingsService(_settings);
        notifications.Save(NotificationPreferences.Default with { Sound = false, Privacy = NotificationPrivacy.SenderOnly });
        notifications.SetAccountEnabled(A, enabled: false);
        notifications.SetAccountEnabled(B, enabled: false);
        int changes = 0;
        notifications.Changed += (_, _) => changes++;
        var cleaner = new NotificationSettingsCleaner(notifications);

        cleaner.RetainOnly(new HashSet<AccountId> { B });

        Assert.Equal(1, changes);
        Assert.True(notifications.Current.IsEnabledFor(A));
        Assert.False(notifications.Current.IsEnabledFor(B));
        Assert.False(notifications.Current.Sound);
        Assert.Equal(NotificationPrivacy.SenderOnly, notifications.Current.Privacy);
        Assert.False(new NotificationSettingsService(_settings).Current.Accounts.ContainsKey(NotificationPreferences.Key(A)));

        int writes = _settings.Writes[NotificationPreferences.SectionName];
        cleaner.RetainOnly(new HashSet<AccountId> { B });
        Assert.Equal(writes, _settings.Writes[NotificationPreferences.SectionName]);
        Assert.Equal(1, changes);
    }
}
