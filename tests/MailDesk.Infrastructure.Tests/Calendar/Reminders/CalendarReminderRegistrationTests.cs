using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Calendar.Reminders;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Contacts.Sync;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;
using CalendarSettingsStore = MailDesk.Infrastructure.Tests.Calendar.Sync.MemorySettingsStore;

namespace MailDesk.Infrastructure.Tests.Calendar.Reminders;

/// <summary>提醒的排程以桌面程式的順序（同步、展開、提醒）登錄後可以取用，排程與它的服務介面是同一個實例。</summary>
public sealed class CalendarReminderRegistrationTests
{
    [Fact]
    public async Task The_reminder_schedule_resolves_after_calendar_sync_and_expansion_with_one_instance()
    {
        using var storage = new TestStorage();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IStorageReader>(storage);
        services.AddSingleton<IStorageWriter>(storage);
        services.AddSingleton<IChangeSetFeed>(storage);
        services.AddSingleton<MailDesk.Core.Settings.ISettingsStore>(new CalendarSettingsStore());
        services.AddSingleton<IAccountSettingsStore>(new FixedAccountSettings());
        services.AddSingleton<ISecretStore, UnusedSecrets>();
        services.AddSingleton<ICalendarReminderSettings>(new FakeReminderSettings());

        services.AddCalendarSync();
        services.AddCalendarExpansion();
        services.AddCalendarReminders();
        await using ServiceProvider provider = services.BuildServiceProvider();

        CalendarReminderScheduler scheduler = provider.GetRequiredService<CalendarReminderScheduler>();
        Assert.Same(scheduler, provider.GetRequiredService<ICalendarReminders>());
        Assert.NotNull(provider.GetRequiredService<CalendarAlarmStore>());
    }

    private sealed class UnusedSecrets : ISecretStore
    {
        public SecretId Create(string value) => throw new NotSupportedException();

        public SecretReadResult Read(SecretId id) => throw new NotSupportedException();

        public void Replace(SecretId id, string value) => throw new NotSupportedException();

        public void Delete(SecretId id) => throw new NotSupportedException();
    }
}
