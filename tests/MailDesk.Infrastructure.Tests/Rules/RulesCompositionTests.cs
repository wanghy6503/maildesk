using System.Text;
using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Rules;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Mime;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace MailDesk.Infrastructure.Tests.Rules;

/// <summary>
/// 以桌面程式使用的註冊方法組合儲存與規則，經由真正的寫入者寫入新到達的郵件：背景的規則執行被提交喚醒、
/// 在內文到達之後評估並經操作日誌寫入動作；註冊的順序錯誤時立即失敗。
/// </summary>
public sealed class RulesCompositionTests : IDisposable
{
    private readonly StorageScratch _scratch = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public async Task The_background_engine_evaluates_new_mail_when_its_body_is_committed()
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(_scratch.Root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddRules();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();
        await host.StartAsync(Token);

        MailStore store = services.GetRequiredService<MailStore>();
        IStorageWriter writer = services.GetRequiredService<IStorageWriter>();
        IStorageReader reader = services.GetRequiredService<IStorageReader>();
        (AccountId account, FolderId inbox) = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                AccountId id = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                FolderId folder = store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
                store.UpsertCollection(t, id, CollectionKind.Folder, "Archive", "/", CollectionRole.Archive);
                return (id, folder);
            },
            Token);
        await services.GetRequiredService<IMailRules>().CreateAsync(
            account,
            new RuleDefinition
            {
                Name = "Invoices",
                Conditions = [new RuleCondition(RuleField.Body, RuleComparison.Contains, "invoice")],
                Actions = [new RuleAction(RuleActionKind.Archive)],
            },
            Token);

        FullMessageSummary summary = MimeTesting.Summary(RuleFixture.Mail("Your bill"), uid: 1);
        var arrivals = new FolderSyncWriter(store, account, inbox, uidValidity: 1, labels: null, arrivals: true);
        StoredMessage stored = await writer.ExecuteAsync(
            WritePriority.Sync, ChangeOrigin.Sync, t => arrivals.WriteMessage(t, summary, IncomingMessageMapper.Map(summary)), Token);
        await WaitUntilAsync(reader, "SELECT count(*) FROM rule_evaluation WHERE awaiting_body = 1", 1);

        StoredContent content = await services.GetRequiredService<ContentStore>().WriteAsync(Encoding.UTF8.GetBytes("Here is the invoice."), Token);
        await writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            t => store.WritePartContent(t, stored.Id, "1", content.Hash.Value, content.Length),
            Token);

        await WaitUntilAsync(reader, "SELECT count(*) FROM rule_evaluation WHERE state = 'evaluated'", 1);
        Assert.Equal("Invoices", (await reader.ReadAsync((c, t) => c.ExecuteScalar<string>("SELECT rule_name FROM operation_batch", transaction: t), Token)));
        await host.StopAsync(Token);
    }

    [Fact]
    public void Registering_rules_before_the_mailbox_storage_fails()
    {
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() => services.AddRules());
    }

    private static async Task WaitUntilAsync(IStorageReader reader, string sql, long expected)
    {
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (await reader.ReadAsync((c, t) => c.ExecuteScalar<long>(sql, transaction: t), Token) != expected)
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for: {sql}");
            await Task.Delay(20, Token);
        }
    }
}
