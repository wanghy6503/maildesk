using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Reminders;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Mime;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MimeKit;

namespace MailDesk.Infrastructure.Tests.Reminders;

/// <summary>
/// 以桌面程式使用的註冊方法組合儲存、本機排程與提醒：提醒的服務是期限排程的處理常式，經由真正的寫入者寫入的新回覆
/// 被交易參與者在同一個交易中自動取消提醒；註冊的順序錯誤時立即失敗。
/// </summary>
public sealed class ReminderCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task A_reply_written_by_sync_cancels_the_reminder_through_the_registered_participant()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddScheduling();
        builder.Services.AddReminders();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();
        await host.StartAsync(Token);

        Assert.Contains(services.GetServices<IScheduleHandler>(), handler => handler.Kind == "reminder");
        MailStore store = services.GetRequiredService<MailStore>();
        IStorageWriter writer = services.GetRequiredService<IStorageWriter>();
        IStorageReader reader = services.GetRequiredService<IStorageReader>();
        (AccountId account, FolderId inbox) = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                AccountId id = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                return (id, store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox));
            },
            Token);
        var arrivals = new FolderSyncWriter(store, account, inbox, uidValidity: 1, labels: null, arrivals: true);
        StoredMessage mine = await WriteAsync(writer, arrivals, Mail("me@example.com", "first@example.com", inReplyTo: null), uid: 1);
        IReminderService reminders = services.GetRequiredService<IReminderService>();
        Assert.Equal(ReminderSetStatus.Set, await reminders.SetAsync(mine.Thread, DateTimeOffset.UtcNow.AddDays(1), Token));

        StoredMessage reply = await WriteAsync(writer, arrivals, Mail("bob@example.org", "second@example.com", inReplyTo: "first@example.com"), uid: 2);

        Assert.Equal(mine.Thread, reply.Thread);
        Assert.Equal("replied", await reader.ReadAsync((c, t) => c.ExecuteScalar<string>("SELECT state FROM reminder", transaction: t), Token));
        Assert.Equal(0L, await reader.ReadAsync((c, t) => c.ExecuteScalar<long>("SELECT count(*) FROM schedule WHERE kind = 'reminder' AND state = 'pending'", transaction: t), Token));

        await host.StopAsync(Token);
    }

    [Fact]
    public void Registering_reminders_before_the_mailbox_storage_fails()
    {
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddReminders());
    }

    private static Task<StoredMessage> WriteAsync(IStorageWriter writer, FolderSyncWriter arrivals, MimeMessage mime, uint uid)
    {
        FullMessageSummary summary = MimeTesting.Summary(mime, uid);
        return writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t => arrivals.WriteMessage(t, summary, IncomingMessageMapper.Map(summary)), Token);
    }

    private static MimeMessage Mail(string from, string messageId, string? inReplyTo)
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(from));
        message.To.Add(MailboxAddress.Parse(from == "me@example.com" ? "bob@example.org" : "me@example.com"));
        message.Subject = "Plans";
        message.MessageId = messageId;
        if (inReplyTo is not null)
        {
            message.InReplyTo = inReplyTo;
        }

        message.Date = DateTimeOffset.UtcNow;
        message.Body = new TextPart("plain") { Text = "Hello" };
        return message;
    }
}
