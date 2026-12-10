using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Maintenance;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Maintenance;

/// <summary>
/// 介面層擁有的逐帳號設定的清理者：只移除不存在的帳號，其他帳號與全域的值不變，沒有要移除的項目時不寫入；
/// 撰寫的預設寄件身分指向已不存在的身分時清除。
/// </summary>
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
    public void The_default_identity_is_cleared_when_it_no_longer_exists_and_the_other_compose_preferences_stay()
    {
        ComposePreferences.Save(_settings, new ComposePreferences { DefaultIdentity = 21, Format = DraftFormat.Plain, Spellcheck = false, ReplyInNewWindow = true });
        List<SendingIdentity> identities = [Identity(11, A), Identity(21, B)];
        var cleaner = new ComposeSettingsCleaner(_settings, () => identities);

        cleaner.RetainOnly(new HashSet<AccountId> { A, B });
        Assert.Equal(21, ComposePreferences.Read(_settings).DefaultIdentity);
        Assert.Equal(1, _settings.Writes[ComposePreferences.SectionName]);

        // 帳號移除之後：身分跟著帳號消失
        identities.RemoveAt(1);
        cleaner.RetainOnly(new HashSet<AccountId> { A });

        ComposePreferences cleaned = ComposePreferences.Read(_settings);
        Assert.Null(cleaned.DefaultIdentity);
        Assert.Equal((DraftFormat.Plain, false, true), (cleaned.Format, cleaned.Spellcheck, cleaned.ReplyInNewWindow));
        Assert.Equal(2, _settings.Writes[ComposePreferences.SectionName]);

        cleaner.RetainOnly(new HashSet<AccountId> { A });
        Assert.Equal(2, _settings.Writes[ComposePreferences.SectionName]);
    }

    [Fact]
    public void An_identity_whose_account_is_gone_or_a_deleted_alias_no_longer_counts_as_the_default()
    {
        ComposePreferences.Save(_settings, new ComposePreferences { DefaultIdentity = 21 });
        new ComposeSettingsCleaner(_settings, () => [Identity(21, B)]).RetainOnly(new HashSet<AccountId> { A });
        Assert.Null(ComposePreferences.Read(_settings).DefaultIdentity);

        ComposePreferences.Save(_settings, new ComposePreferences { DefaultIdentity = 22 });
        new ComposeSettingsCleaner(_settings, () => [Identity(21, B)]).RetainOnly(new HashSet<AccountId> { A, B });
        Assert.Null(ComposePreferences.Read(_settings).DefaultIdentity);
    }

    [Fact]
    public void Without_a_default_identity_the_identities_are_not_read_and_a_failed_read_keeps_the_preference()
    {
        new ComposeSettingsCleaner(_settings, () => throw new InvalidOperationException("must not be read")).RetainOnly(new HashSet<AccountId> { A });
        Assert.False(_settings.Writes.ContainsKey(ComposePreferences.SectionName));

        ComposePreferences.Save(_settings, new ComposePreferences { DefaultIdentity = 11 });
        var failing = new ComposeSettingsCleaner(_settings, () => throw new IOException("database"));

        Assert.Throws<IOException>(() => failing.RetainOnly(new HashSet<AccountId> { A }));
        Assert.Equal(11, ComposePreferences.Read(_settings).DefaultIdentity);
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

    private static SendingIdentity Identity(long id, AccountId account) =>
        new(new IdentityId(id), account, $"user{id}@example.com", string.Empty, null, null, IsAccountIdentity: false, SortOrder: 0, Version: 1);
}
