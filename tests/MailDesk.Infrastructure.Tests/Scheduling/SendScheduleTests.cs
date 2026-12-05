using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Scheduling;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Sending;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Scheduling;

/// <summary>
/// 以註冊方法組合排程服務與寄送：寄送直接寫入的排程因為寄送的變動通知而被排定，倒數到期時寄送改為待送出；
/// 睡眠或應用程式沒有執行而錯過的延後寄送成為需要處理（排程已錯過），不自動寄出；同一種類重複登錄時無法建立服務。
/// </summary>
public sealed class SendScheduleTests : IDisposable
{
    private readonly StorageScratch _scratch = new();
    private readonly SchedulerClock _clock = new(SchedulingFixture.Start);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _scratch.Dispose();
    }

    [Fact]
    public void The_registration_exposes_one_scheduler_as_the_notification_target_and_a_hosted_service()
    {
        using IHost host = Build();
        IServiceProvider services = host.Services;

        ScheduleService scheduler = services.GetRequiredService<ScheduleService>();
        Assert.Same(scheduler, services.GetRequiredService<ILocalScheduler>());
        Assert.Contains(services.GetServices<IHostedService>(), service => ReferenceEquals(service, scheduler));
        Assert.IsType<StorageScheduleReader>(services.GetRequiredService<IScheduleReader>());
        Assert.Same(services.GetRequiredService<ScheduleStore>(), services.GetRequiredService<ScheduleStore>());
    }

    [Fact]
    public void Two_handlers_for_the_send_kind_prevent_the_scheduler_from_being_created()
    {
        using IHost host = Build(services => services.AddSingleton<IScheduleHandler>(new RecordingScheduleHandler(SendScheduleHandler.ScheduleKind)));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => host.Services.GetRequiredService<ScheduleService>());
        Assert.Contains("'send'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_countdown_written_by_the_submission_fires_on_time_and_queues_the_submission()
    {
        using IHost host = Build();
        await host.StartAsync(Token);
        ScheduleService scheduler = host.Services.GetRequiredService<ScheduleService>();
        using var changes = new ChangeCounter(host.Services.GetRequiredService<SubmissionChangeNotifier>());

        SubmissionId submission = await SubmitAsync(host.Services, request => request with { Countdown = TimeSpan.FromSeconds(5) });
        await changes.WaitForCountAsync(1);
        await scheduler.WhenIdleAsync().WaitAsync(StorageScratch.Timeout, Token);
        Assert.Equal(SubmissionState.Scheduled, await StateAsync(host.Services, submission));

        _clock.Advance(TimeSpan.FromSeconds(5));
        await scheduler.WhenIdleAsync().WaitAsync(StorageScratch.Timeout, Token);

        Assert.Equal(SubmissionState.Queued, await StateAsync(host.Services, submission));
        ScheduleEntry schedule = Assert.Single(await host.Services.GetRequiredService<IScheduleReader>().ListAsync(SendScheduleHandler.ScheduleKind, submission.Value, Token));
        Assert.Equal((ScheduleState.Fired, SchedulingFixture.Start.AddSeconds(5)), (schedule.State, schedule.FiredAt));
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task A_delayed_send_whose_time_passed_while_asleep_needs_attention_after_resume()
    {
        using IHost host = Build();
        await host.StartAsync(Token);
        ScheduleService scheduler = host.Services.GetRequiredService<ScheduleService>();
        using var changes = new ChangeCounter(host.Services.GetRequiredService<SubmissionChangeNotifier>());
        SubmissionId submission = await SubmitAsync(host.Services, request => request with { SendAt = SchedulingFixture.Start.AddHours(2) });
        await changes.WaitForCountAsync(1);
        await scheduler.WhenIdleAsync().WaitAsync(StorageScratch.Timeout, Token);

        _clock.Jump(TimeSpan.FromHours(2) + TimeSpan.FromSeconds(61));
        host.Services.GetRequiredService<ILocalScheduler>().Reevaluate();
        await scheduler.WhenIdleAsync().WaitAsync(StorageScratch.Timeout, Token);

        OutboxEntry entry = (await host.Services.GetRequiredService<ISubmissionReader>().GetAsync(submission, Token))!;
        Assert.Equal(SubmissionState.NeedsAttention, entry.State);
        Assert.Equal(SubmissionAttentionReason.ScheduleMissed, entry.AttentionReason);
        Assert.Equal(new SubmissionSchedule(SchedulingFixture.Start.AddHours(2), IsDelayed: true), entry.Schedule);
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task A_delayed_send_that_came_due_while_the_app_was_closed_is_missed_at_startup()
    {
        using IHost host = Build();
        SubmissionId submission = await SubmitAsync(host.Services, request => request with { SendAt = SchedulingFixture.Start.AddHours(2) });
        _clock.Jump(TimeSpan.FromHours(3));

        await host.StartAsync(Token);
        await host.Services.GetRequiredService<ScheduleService>().WhenIdleAsync().WaitAsync(StorageScratch.Timeout, Token);

        OutboxEntry entry = (await host.Services.GetRequiredService<ISubmissionReader>().GetAsync(submission, Token))!;
        Assert.Equal(SubmissionState.NeedsAttention, entry.State);
        Assert.Equal(SubmissionAttentionReason.ScheduleMissed, entry.AttentionReason);
        await host.StopAsync(Token);
    }

    private IHost Build(Action<IServiceCollection>? configure = null)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddSingleton<IDraftSubmissionParticipant>(new FakeDraftParticipant());
        builder.Services.AddSending();
        builder.Services.AddScheduling();
        configure?.Invoke(builder.Services);
        IHost host = builder.Build();
        host.Services.GetRequiredService<MigrationRunner>().Migrate();
        return host;
    }

    private static Task<SubmissionId> SubmitAsync(IServiceProvider services, Func<NewSubmission, NewSubmission> configure)
    {
        MailStore mail = services.GetRequiredService<MailStore>();
        SubmissionStore store = services.GetRequiredService<SubmissionStore>();
        return services.GetRequiredService<IStorageWriter>().ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                AccountId account = mail.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                var identity = new IdentityId(t.Connection.ExecuteScalar<long>("SELECT id FROM identity WHERE account_id = @id", new { id = account.Value }, t.Transaction));
                var draft = new DraftId(t.Connection.ExecuteScalar<long>(
                    "INSERT INTO draft (account_id, identity_id, kind, header_message_id, created_at, updated_at) VALUES (@id, @identity, 'new', '<d@example.com>', 0, 0) RETURNING id",
                    new { id = account.Value, identity = identity.Value },
                    t.Transaction));
                return store.Create(t, configure(SendingFixture.Request(account, identity, draft)));
            },
            Token);
    }

    private static async Task<SubmissionState?> StateAsync(IServiceProvider services, SubmissionId submission) =>
        (await services.GetRequiredService<ISubmissionReader>().GetAsync(submission, Token))?.State;
}
