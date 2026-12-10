using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.Invitations;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Contacts.Sync;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using CalendarSettingsStore = MailDesk.Infrastructure.Tests.Calendar.Sync.MemorySettingsStore;

namespace MailDesk.Infrastructure.Tests.Calendar.Invitations;

/// <summary>寄出邀請的登錄在行事曆的同步之前或之後都取代預設的規劃者，寄送服務是需要處理的來源與主機服務。</summary>
public sealed class CalendarInvitationsRegistrationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_client_planner_replaces_the_default_in_either_order(bool afterSync)
    {
        using var storage = new TestStorage();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IStorageReader>(storage);
        services.AddSingleton<IStorageWriter>(storage);
        services.AddSingleton<IChangeSetFeed>(storage);
        services.AddSingleton<MailDesk.Core.Settings.ISettingsStore>(new CalendarSettingsStore());
        services.AddSingleton<IAccountSettingsStore>(new FixedAccountSettings());

        if (afterSync)
        {
            services.AddCalendarSync();
            services.AddCalendarInvitations();
        }
        else
        {
            services.AddCalendarInvitations();
            services.AddCalendarSync();
        }

        await using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<CalendarInvitationPlanner>(provider.GetRequiredService<ICalendarInvitationPlanner>());
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(ICalendarInvitationPlanner));
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(ICalendarInvitations));
        Assert.Single(services, descriptor => descriptor.ServiceType == typeof(CalendarInvitationSender));
        Assert.Equal(3, services.Count(descriptor => descriptor.ServiceType == typeof(IHostedService)));
    }
}
