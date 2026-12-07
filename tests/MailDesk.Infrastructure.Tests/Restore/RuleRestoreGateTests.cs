using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Core.Rules;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Restore;
using MailDesk.Infrastructure.Rules;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Mime;
using MailDesk.Infrastructure.Tests.Rules;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Restore;

/// <summary>
/// 規則的閘門與新到達的基準時間：還原後的暫停中規則不評估、新郵件不記為待評估，解除時規則被喚醒；
/// 解除之後只有伺服器在解除之後才收到的郵件算新到達，之前收到的（恢復後第一次同步才帶進來的）不被規則處理。
/// </summary>
public sealed class RuleRestoreGateTests : IDisposable
{
    private readonly RuleFixture _rules = new();
    private uint _nextUid = 500;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _rules.Dispose();

    [Fact]
    public async Task While_held_pending_messages_are_not_evaluated_and_the_release_wakes_the_rules()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Reports", [Subject("Report")], [new RuleAction(RuleActionKind.Star)]);
        StoredMessage waiting = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Monthly report"));
        using RuleEngine engine = Engine(new TestRestoreHold());

        Assert.Equal(0, await engine.ProcessPendingAsync(Token));

        Assert.Equal("pending", _rules.Evaluation(waiting.Id)?.State);
        Assert.False(_rules.Flags(waiting.Id).Starred);
        Assert.Empty(_rules.Batches());
    }

    [Fact]
    public async Task The_registered_background_rules_wait_for_the_release_and_then_evaluate()
    {
        using var scratch = new StorageScratch();
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = "MailDesk.Tests" });
        builder.Services.AddSingleton(ProfileLayout.Resolve(scratch.Root));
        builder.Services.AddMailboxStorage();
        builder.Services.AddRules();
        using IHost host = builder.Build();
        IServiceProvider services = host.Services;
        services.GetRequiredService<MigrationRunner>().Migrate();
        IStorageWriter writer = services.GetRequiredService<IStorageWriter>();
        IStorageReader reader = services.GetRequiredService<IStorageReader>();
        MailStore store = services.GetRequiredService<MailStore>();
        (AccountId account, FolderId inbox) = await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                AccountId id = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                return (id, store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox));
            },
            Token);
        await services.GetRequiredService<IMailRules>().CreateAsync(
            account,
            new RuleDefinition { Name = "Reports", Conditions = [Subject("Report")], Actions = [new RuleAction(RuleActionKind.Star)] },
            Token);
        FullMessageSummary summary = MimeTesting.Summary(RuleFixture.Mail("Monthly report"), uid: 1);
        var arrivals = new FolderSyncWriter(store, account, inbox, uidValidity: 1, labels: null, arrivals: true);
        await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t => arrivals.WriteMessage(t, summary, IncomingMessageMapper.Map(summary)), Token);

        // 等待評估的郵件留著，資料庫進入暫停（還原的設定檔第一次啟動時就是這樣）
        await writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Connection.Execute(
                "INSERT INTO restore_hold (id, backup_created_at, backup_scope, app_version, restored_at) VALUES (1, 0, 'user_data', '1.0.0', 1)",
                transaction: t.Transaction),
            Token);
        IRestoreHold hold = services.GetRequiredService<IRestoreHold>();
        await host.StartAsync(Token);
        await Task.Delay(300, Token);

        Assert.True(hold.IsHeld);
        Assert.Equal("pending", await ScalarAsync<string>(reader, "SELECT state FROM rule_evaluation"));
        Assert.Equal(0L, await ScalarAsync<long>(reader, "SELECT count(*) FROM operation_batch"));

        await hold.ReleaseAsync(Token);

        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (await ScalarAsync<string>(reader, "SELECT state FROM rule_evaluation") != "evaluated")
        {
            Assert.True(DateTime.UtcNow < deadline, "The rules did not run after the release.");
            await Task.Delay(20, Token);
        }

        Assert.Equal("Reports", await ScalarAsync<string>(reader, "SELECT rule_name FROM operation_batch"));
        await host.StopAsync(Token);
        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task After_the_release_only_mail_the_server_received_after_it_is_handled_by_the_rules()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Reports", [Subject("Report")], [new RuleAction(RuleActionKind.Star)]);
        StoredMessage beforeBackup = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Report before the backup"));
        Assert.Equal("pending", _rules.Evaluation(beforeBackup.Id)?.State);

        RestoredDatabasePreparation.Apply(_rules.Connection, TestRestoreHold.Origin, RuleFixture.Start.AddHours(1));
        var hold = new TestRestoreHold();
        StoredMessage duringHold = await ArriveAsync(mailbox, "Report during the hold", RuleFixture.Start.AddHours(2));

        DateTimeOffset releasedAt = RuleFixture.Start.AddHours(3);
        await ReleaseAsync(hold, releasedAt);

        // 恢復之後的第一次同步：伺服器在解除之前收到的（備份之後才到達）與之後才收到的
        StoredMessage arrivedBefore = await ArriveAsync(mailbox, "Report sent before the release", releasedAt.AddMinutes(-30));
        StoredMessage arrivedAfter = await ArriveAsync(mailbox, "Report sent after the release", releasedAt.AddMinutes(5));
        using RuleEngine engine = Engine(hold);
        int evaluated = await engine.ProcessPendingAsync(Token);

        Assert.Equal(1, evaluated);
        Assert.Null(_rules.Evaluation(beforeBackup.Id));
        Assert.Null(_rules.Evaluation(duringHold.Id));
        Assert.Null(_rules.Evaluation(arrivedBefore.Id));
        Assert.Equal("evaluated", _rules.Evaluation(arrivedAfter.Id)?.State);
        Assert.False(_rules.Flags(beforeBackup.Id).Starred);
        Assert.False(_rules.Flags(duringHold.Id).Starred);
        Assert.False(_rules.Flags(arrivedBefore.Id).Starred);
        Assert.True(_rules.Flags(arrivedAfter.Id).Starred);
    }

    [Fact]
    public async Task A_profile_that_was_not_restored_records_and_evaluates_new_mail_as_before()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Reports", [Subject("Report")], [new RuleAction(RuleActionKind.Star)]);
        StoredMessage arrived = await ArriveAsync(mailbox, "Old report", RuleFixture.Start.AddYears(-1));
        using RuleEngine engine = Engine(new TestRestoreHold(held: false));

        Assert.Equal(1, await engine.ProcessPendingAsync(Token));
        Assert.True(_rules.Flags(arrived.Id).Starred);
    }

    /// <summary>以還原核對的方式解除：資料庫中保存解除的時間，再通知訂閱者。</summary>
    private async Task ReleaseAsync(TestRestoreHold hold, DateTimeOffset releasedAt)
    {
        await _rules.WriteAsync(t => t.Connection.Execute(
            "UPDATE restore_hold SET released_at = @at",
            new { at = releasedAt.ToUnixTimeMilliseconds() },
            t.Transaction));
        hold.Release(releasedAt);
    }

    /// <summary>同步的新郵件步驟寫入一封伺服器在 <paramref name="receivedAt"/> 收到（INTERNALDATE）的郵件。</summary>
    private Task<StoredMessage> ArriveAsync(TestMailbox mailbox, string subject, DateTimeOffset receivedAt)
    {
        FullMessageSummary summary = MimeTesting.Summary(RuleFixture.Mail(subject), _nextUid++) with { InternalDate = receivedAt };
        var writer = new FolderSyncWriter(_rules.Store, mailbox.Account, mailbox.Arrival, uidValidity: 1, labels: null, arrivals: true);
        return _rules.WriteAsync(t => writer.WriteMessage(t, summary, IncomingMessageMapper.Map(summary)));
    }

    private RuleEngine Engine(TestRestoreHold hold) => new(
        _rules.Storage,
        _rules.Storage,
        _rules.Storage,
        _rules.Rules,
        _rules.Operations,
        _rules.Recorder,
        _rules.Content,
        new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance),
        _rules.Time,
        NullLogger<RuleEngine>.Instance,
        restoreHold: hold);

    private static RuleCondition Subject(string value) => new(RuleField.Subject, RuleComparison.Contains, value);

    private static Task<T> ScalarAsync<T>(IStorageReader reader, string sql) =>
        reader.ReadAsync((connection, transaction) => connection.ExecuteScalar<T>(sql, transaction: transaction)!, Token);
}
