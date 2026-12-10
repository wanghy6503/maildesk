using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar;
using MailDesk.Infrastructure.Calendar.Expansion;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Contacts.Sync;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using CalendarSettingsStore = MailDesk.Infrastructure.Tests.Calendar.Sync.MemorySettingsStore;

namespace MailDesk.Infrastructure.Tests.Calendar;

/// <summary>
/// 行事曆的同步與展開以桌面程式相同的順序登錄後可以互相取用：儲存同時是資源來源，系列跨度由展開提供，
/// 發生的查詢讀取同一個儲存與行事曆清單，同步服務是主機服務，收到含行事曆部分的新郵件的通知也是。
/// </summary>
public sealed class CalendarRegistrationTests
{
    [Fact]
    public async Task Calendar_sync_and_expansion_resolve_together_with_one_store_and_one_hosted_sync()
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

        services.AddCalendarSync();
        services.AddCalendarExpansion();
        await using ServiceProvider provider = services.BuildServiceProvider();

        CalendarStore store = provider.GetRequiredService<CalendarStore>();
        Assert.Same(store, provider.GetRequiredService<ICalendarResourceSource>());
        Assert.IsType<CalendarSeriesSpans>(provider.GetRequiredService<ICalendarSeriesSpans>());
        Assert.IsType<CalendarOccurrenceQuery>(provider.GetRequiredService<ICalendarOccurrenceQuery>());
        CalendarSyncService sync = provider.GetRequiredService<CalendarSyncService>();
        Assert.Same(sync, provider.GetRequiredService<ICalendarSync>());
        IHostedService[] hosted = [.. provider.GetServices<IHostedService>()];
        Assert.Same(sync, Assert.Single(hosted, service => service is CalendarSyncService));
        Assert.Single(hosted, service => service is CalendarMailArrivals);
        Assert.NotNull(provider.GetRequiredService<ICalendarWrites>());
        Assert.NotNull(provider.GetRequiredService<ICalendarDisplaySettings>());

        // 事件的編輯、移除被取消的事件與復原是同一個實例；沒有其他規劃者時不記錄邀請
        ICalendarEditing editing = provider.GetRequiredService<ICalendarEditing>();
        Assert.Same(editing, provider.GetRequiredService<ICalendarUndo>());
        Assert.Same(editing, provider.GetRequiredService<ICalendarCancellations>());
        Assert.IsType<CalendarEditingService>(editing);
        Assert.IsType<NoCalendarInvitations>(provider.GetRequiredService<ICalendarInvitationPlanner>());
    }

    [Fact]
    public async Task A_planner_registered_with_replace_after_calendar_sync_is_the_one_used()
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

        services.AddCalendarSync();
        services.Replace(ServiceDescriptor.Singleton<ICalendarInvitationPlanner, OtherPlanner>());
        await using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<OtherPlanner>(provider.GetRequiredService<ICalendarInvitationPlanner>());
    }

    private sealed class OtherPlanner : ICalendarInvitationPlanner
    {
        public IReadOnlyList<CalendarInvitationPlan> Plan(CalendarInvitationInput input) => [];
    }

    private sealed class UnusedSecrets : ISecretStore
    {
        public SecretId Create(string value) => throw new NotSupportedException();

        public SecretReadResult Read(SecretId id) => throw new NotSupportedException();

        public void Replace(SecretId id, string value) => throw new NotSupportedException();

        public void Delete(SecretId id) => throw new NotSupportedException();
    }
}
