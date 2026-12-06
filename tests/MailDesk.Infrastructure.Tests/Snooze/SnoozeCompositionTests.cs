using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Snooze;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Mime;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MimeKit;

namespace MailDesk.Infrastructure.Tests.Snooze;

/// <summary>
/// 以桌面程式使用的註冊方法組合儲存、本機排程與稍後處理：稍後處理的服務是喚回排程的處理常式，
/// 經由真正的寫入者寫入的新回覆被交易參與者記下並由主機服務提早喚回；註冊的順序錯誤時立即失敗。
/// </summary>
public sealed class SnoozeCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task A_reply_written_by_sync_wakes_the_conversation_through_the_hosted_service()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddScheduling();
        builder.Services.AddSnooze();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();
        await host.StartAsync(Token);

        Assert.Contains(services.GetServices<IScheduleHandler>(), handler => handler.Kind == "snooze");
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
        StoredMessage original = await WriteAsync(writer, arrivals, Mail("first@example.com", inReplyTo: null), uid: 1);
        await services.GetRequiredService<ISnoozeService>().SnoozeAsync([original.Thread], DateTimeOffset.UtcNow.AddDays(1), Token);

        StoredMessage reply = await WriteAsync(writer, arrivals, Mail("second@example.com", inReplyTo: "first@example.com"), uid: 2);

        Assert.Equal(original.Thread, reply.Thread);
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (await reader.ReadAsync((c, t) => c.ExecuteScalar<string>("SELECT state FROM snooze", transaction: t), Token) != "woken")
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the reply to wake the conversation.");
            await Task.Delay(20, Token);
        }

        await host.StopAsync(Token);
    }

    [Fact]
    public void Registering_snooze_before_the_mailbox_storage_fails()
    {
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddSnooze());
    }

    private static Task<StoredMessage> WriteAsync(IStorageWriter writer, FolderSyncWriter arrivals, MimeMessage mime, uint uid)
    {
        FullMessageSummary summary = MimeTesting.Summary(mime, uid);
        return writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t => arrivals.WriteMessage(t, summary, IncomingMessageMapper.Map(summary)), Token);
    }

    private static MimeMessage Mail(string messageId, string? inReplyTo)
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse("bob@example.org"));
        message.To.Add(MailboxAddress.Parse("me@example.com"));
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
