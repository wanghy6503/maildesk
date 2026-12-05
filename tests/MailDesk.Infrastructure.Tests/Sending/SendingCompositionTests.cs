using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>
/// 以註冊方法與主機組合寄送：命令與入口是同一個實例、讀取、寄送排程的擁有者與快照的內容參照都已登錄，
/// 由容器組出的元件可以建立並讀出一筆寄送。
/// </summary>
public sealed class SendingCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task The_registered_services_create_and_read_a_submission()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddSingleton<IDraftSubmissionParticipant>(new FakeDraftParticipant());
        builder.Services.AddSending();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();

        SubmissionService service = services.GetRequiredService<SubmissionService>();
        Assert.Same(service, services.GetRequiredService<ISubmissionCommands>());
        Assert.IsType<StorageSubmissionReader>(services.GetRequiredService<ISubmissionReader>());
        Assert.Contains(services.GetServices<IScheduleHandler>(), handler => handler.Kind == SendScheduleHandler.ScheduleKind);
        Assert.Contains(services.GetServices<IContentReferenceSource>(), source => source is SubmissionContentSource);

        IStorageWriter writer = services.GetRequiredService<IStorageWriter>();
        MailStore mail = services.GetRequiredService<MailStore>();
        SubmissionStore store = services.GetRequiredService<SubmissionStore>();
        SubmissionId submission = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                AccountId account = mail.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                var identity = new IdentityId(t.Connection.ExecuteScalar<long>("SELECT id FROM identity WHERE account_id = @id", new { id = account.Value }, t.Transaction));
                var draft = new DraftId(t.Connection.ExecuteScalar<long>(
                    "INSERT INTO draft (account_id, kind, header_message_id, created_at, updated_at) VALUES (@id, 'new', '<d@example.com>', 0, 0) RETURNING id",
                    new { id = account.Value },
                    t.Transaction));
                return store.Create(t, SendingFixture.Request(account, identity, draft));
            },
            Token);

        OutboxEntry entry = Assert.Single(await services.GetRequiredService<ISubmissionReader>().ListAsync(Token));
        Assert.Equal(submission, entry.Id);
        Assert.Equal(SubmissionState.Queued, entry.State);
        Assert.Equal(0, await service.RecoverInterruptedAsync(Token));
        SqliteConnection.ClearAllPools();
    }
}
