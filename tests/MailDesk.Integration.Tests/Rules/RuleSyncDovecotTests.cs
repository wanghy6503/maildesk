using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Rules;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Rules;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Operations;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailKit;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Rules;

/// <summary>
/// 規則在真實的 IMAP 伺服器上只套用於新到達的郵件：初次同步的大量歷史郵件（跨過第一段回補）不被評估、不被搬動；
/// 之後到達收件匣的郵件依規則經操作日誌封存到伺服器的封存資料夾，自己寄出的郵件與草稿不套用。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class RuleSyncDovecotTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Rules_leave_the_initial_history_sync_alone_and_archive_only_mail_that_arrives_afterwards()
    {
        var recorder = new RuleArrivalRecorder(TimeProvider.System);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, participants: [recorder]);
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(1000, firstSeed: 1), _cancellationToken);
        var rules = new RuleStore(harness.Writer, harness.Reader, TimeProvider.System);
        await rules.CreateAsync(
            harness.AccountId,
            new RuleDefinition
            {
                Name = "Everyone",
                Conditions = [new RuleCondition(RuleField.From, RuleComparison.Contains, "example")],
                Actions = [new RuleAction(RuleActionKind.Archive)],
            },
            _cancellationToken);
        using var engine = new RuleEngine(
            harness.Writer,
            harness.Reader,
            harness.Writer,
            rules,
            new MailOperations(harness.Writer, harness.Operations, new MailActionPlanner()),
            recorder,
            harness.Content,
            new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance),
            TimeProvider.System,
            NullLogger<RuleEngine>.Instance);

        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 初次同步跨過第一段回補（750 個 UID）：一封都沒有記為待評估，也沒有任何操作
        Assert.Equal(0, await engine.ProcessPendingAsync(_cancellationToken));
        Assert.Equal(0, (await harness.QueryAsync<long>("SELECT count(*) FROM rule_evaluation")).Single());
        Assert.Equal(0, (await harness.QueryAsync<long>("SELECT count(*) FROM operation")).Single());

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            await seeder.AppendAsync(
                "INBOX",
                [
                    new TestMessageBuilder(5001).WithFrom("Alice Example", "alice@example.com").WithMessageId("arrived@example.com").Build(),
                    new TestMessageBuilder(5002).WithFrom("Me", harness.Account.UserName).WithMessageId("mine@example.com").Build(),
                    new TestMessageBuilder(5003).WithFlags(MessageFlags.Draft).WithMessageId("draft@example.com").Build(),
                ],
                _cancellationToken);
        }

        await harness.SyncNowAsync();
        Assert.Equal(1, await engine.ProcessPendingAsync(_cancellationToken));
        long arrived = (await harness.MessageIdOfAsync("arrived@example.com"))!.Value;
        Assert.Equal(
            ["evaluated"],
            await harness.QueryAsync<string>("SELECT state FROM rule_evaluation WHERE message_id = @Id", new { Id = arrived }));
        Assert.Equal(1, (await harness.QueryAsync<long>("SELECT count(*) FROM rule_evaluation")).Single());

        long operation = (await harness.QueryAsync<long>("SELECT id FROM operation")).Single();
        await harness.WaitForOperationAsync(operation, OperationState.Done);
        Assert.Equal(["Everyone"], await harness.QueryAsync<string>("SELECT rule_name FROM operation_batch"));

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            IReadOnlyList<ServerMessage> inbox = (await seeder.GetFolderStateAsync("INBOX", _cancellationToken)).Messages;
            IReadOnlyList<ServerMessage> archive = (await seeder.GetFolderStateAsync("Archive", _cancellationToken)).Messages;
            Assert.Equal(1002, inbox.Count);
            Assert.Contains(inbox, m => m.MessageId == "mine@example.com");
            Assert.Contains(inbox, m => m.MessageId == "draft@example.com");
            Assert.Equal(["arrived@example.com"], archive.Select(m => m.MessageId));
        }

        FolderId archiveFolder = await harness.FolderAsync("Archive");
        Assert.Equal(
            [archiveFolder.Value],
            await harness.QueryAsync<long>("SELECT folder_id FROM placement WHERE message_id = @Id", new { Id = arrived }));
        harness.AssertBareExpunges();
        await harness.AssertConsistentAsync();
    }
}
