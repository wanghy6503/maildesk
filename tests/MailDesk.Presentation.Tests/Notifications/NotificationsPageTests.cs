using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Notifications;

/// <summary>新郵件通知的設定的擁有者：預設值、保存、變更事件、逐帳號的開關與帳號被移除時的清理。</summary>
public sealed class NotificationSettingsServiceTests
{
    private static readonly AccountId Account = new(7);

    private readonly InMemorySettingsStore _store = new();

    [Fact]
    public void Everything_is_on_by_default_and_reading_the_defaults_writes_nothing()
    {
        var settings = new NotificationSettingsService(_store);

        Assert.True(settings.Current.Enabled);
        Assert.True(settings.Current.Sound);
        Assert.True(settings.Current.CalendarReminders);
        Assert.Equal(NotificationPrivacy.SenderSubjectAndSummary, settings.Current.Privacy);
        Assert.True(settings.Current.IsEnabledFor(Account));
        Assert.False(_store.Writes.ContainsKey(NotificationPreferences.SectionName));
    }

    [Fact]
    public void Saving_a_change_raises_the_changed_event_and_saving_the_same_values_again_does_not()
    {
        var settings = new NotificationSettingsService(_store);
        int changes = 0;
        settings.Changed += (_, _) => changes++;

        settings.Save(settings.Current with { Sound = false });
        settings.Save(settings.Current with { Sound = false });

        Assert.Equal(1, changes);
        Assert.Equal(1, _store.Writes[NotificationPreferences.SectionName]);
        Assert.False(new NotificationSettingsService(_store).Current.Sound);
    }

    [Fact]
    public void An_account_can_be_switched_off_on_its_own_and_is_forgotten_when_the_account_is_removed()
    {
        var settings = new NotificationSettingsService(_store);

        settings.SetAccountEnabled(Account, false);
        Assert.False(settings.Current.IsEnabledFor(Account));
        Assert.True(settings.Current.IsEnabledFor(new AccountId(8)));

        settings.Forget(Account);
        Assert.Empty(settings.Current.Accounts);
        Assert.True(settings.Current.IsEnabledFor(Account));

        // 沒有這個帳號的設定時不再寫入
        int writes = _store.Writes[NotificationPreferences.SectionName];
        settings.Forget(Account);
        Assert.Equal(writes, _store.Writes[NotificationPreferences.SectionName]);
    }

    [Fact]
    public void Entries_the_settings_file_cannot_name_an_account_with_are_dropped_when_they_are_read()
    {
        _store.Write(NotificationPreferences.SectionName, NotificationPreferences.Default with
        {
            Privacy = (NotificationPrivacy)99,
            Accounts = new Dictionary<string, bool> { ["7"] = false, ["not-an-account"] = false, ["0"] = false },
        });

        var settings = new NotificationSettingsService(_store);

        Assert.Equal(NotificationPrivacy.SenderSubjectAndSummary, settings.Current.Privacy);
        Assert.Equal(["7"], settings.Current.Accounts.Keys);
    }
}

/// <summary>設定中心的通知頁面：登錄的資料、三個設定的保存，以及 Windows 關閉通知時的說明與連結。</summary>
public sealed class NotificationsPageTests : IDisposable
{
    private readonly InMemorySettingsStore _store = new();
    private readonly FakeNotificationSystemState _system = new();
    private readonly NotificationSettingsService _settings;
    private readonly NotificationsPage _page;

    public NotificationsPageTests()
    {
        _settings = new NotificationSettingsService(_store);
        _page = new NotificationsPage(_settings, _system);
    }

    public void Dispose() => _page.Dispose();

    [Fact]
    public void The_page_belongs_to_notifications_and_reminders_and_can_be_searched_by_its_five_items()
    {
        Assert.Equal("notifications", NotificationsPage.Descriptor.Id);
        Assert.Equal(SettingsCategory.NotificationsAndReminders, NotificationsPage.Descriptor.Category);
        Assert.Equal(100, NotificationsPage.Descriptor.Order);
        Assert.Equal(NotificationStrings.Get("PageTitle"), NotificationsPage.Descriptor.Title());

        IReadOnlyList<SettingsSearchEntry> entries = NotificationsPage.Descriptor.SearchEntries();
        Assert.Equal(["enabled", "privacy", "sound", "calendarReminders", "system"], entries.Select(entry => entry.ItemId));
        Assert.All(entries, entry =>
        {
            Assert.NotEmpty(entry.Title);
            Assert.NotEmpty(entry.Description);
            Assert.NotEmpty(entry.Keywords);
        });
    }

    [Fact]
    public async Task The_page_starts_from_the_saved_settings()
    {
        _settings.Save(NotificationPreferences.Default with { Enabled = false, Sound = false, Privacy = NotificationPrivacy.SenderOnly });

        await _page.LoadAsync();

        Assert.False(_page.Enabled);
        Assert.False(_page.Sound);
        Assert.True(_page.IsSenderOnly);
        Assert.False(_page.IsSenderSubjectAndSummary);
        Assert.False(_page.IsAccountOnly);
    }

    [Fact]
    public void Each_change_is_saved_at_once()
    {
        _page.Enabled = false;
        _page.Sound = false;
        _page.IsAccountOnly = true;

        Assert.False(_settings.Current.Enabled);
        Assert.False(_settings.Current.Sound);
        Assert.Equal(NotificationPrivacy.AccountOnly, _settings.Current.Privacy);
        Assert.Equal(NotificationPrivacy.AccountOnly, new NotificationSettingsService(_store).Current.Privacy);
    }

    [Fact]
    public async Task The_calendar_reminder_switch_starts_on_and_turning_it_off_is_saved_on_its_own()
    {
        await _page.LoadAsync();
        Assert.True(_page.CalendarReminders);
        var changed = new List<string?>();
        _page.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        _page.CalendarReminders = false;

        Assert.False(_settings.Current.CalendarReminders);
        Assert.False(new NotificationSettingsService(_store).Current.CalendarReminders);
        Assert.True(_settings.Current.Enabled);
        Assert.True(_settings.Current.Sound);
        Assert.Contains(nameof(NotificationsPage.CalendarReminders), changed);
    }

    [Fact]
    public void Unselecting_one_of_the_privacy_options_does_not_change_anything_on_its_own()
    {
        _page.IsAccountOnly = true;

        _page.IsAccountOnly = false;

        Assert.Equal(NotificationPrivacy.AccountOnly, _settings.Current.Privacy);
    }

    [Fact]
    public async Task The_page_explains_it_when_Windows_has_turned_the_notifications_off()
    {
        Assert.Null(_page.SystemDisabledNote);

        _system.AreNotificationsAllowed = false;
        await _page.LoadAsync();

        Assert.Equal(NotificationStrings.Get("SystemDisabled"), _page.SystemDisabledNote);
    }

    [Fact]
    public void The_link_opens_the_system_notification_settings_and_says_so_when_it_cannot()
    {
        _page.OpenSystemSettingsCommand.Execute(null);
        Assert.Equal(1, _system.Opened);
        Assert.Null(_page.Message);

        _system.CanOpenSystemSettings = false;
        _page.OpenSystemSettingsCommand.Execute(null);

        Assert.Equal(NotificationStrings.Get("SystemSettingsFailed"), _page.Message);
    }
}
