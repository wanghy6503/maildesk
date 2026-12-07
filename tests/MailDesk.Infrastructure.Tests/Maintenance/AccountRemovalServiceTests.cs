using System.Text;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Infrastructure.Ai.Access;
using MailDesk.Infrastructure.Ai.Triage;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Maintenance;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Accounts;
using MailDesk.Infrastructure.Tests.Conversion;
using MailDesk.Infrastructure.Tests.Restore;
using MailDesk.Infrastructure.Tests.Storage;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Maintenance;

/// <summary>
/// 移除帳號的流程：確認前讀出的影響只計算這個帳號（草稿、待寄與排程中、本機排程、規則、AI 的設定、本機封存的郵件數），
/// 移除之後這個帳號留下的排程與逐帳號設定都消失而另一個帳號完全不變，本機封存帳號可以移除，還原後的暫停期間不撤銷授權。
/// </summary>
public sealed class AccountRemovalServiceTests : IAsyncDisposable
{
    private readonly AccountUseCaseHarness _harness;
    private readonly MemorySettingsStore _settings = new();
    private readonly SmartTriageSettingsService _triage;
    private readonly MailboxAccessPolicy _access;
    private readonly AccountRemovalService _removal;

    public AccountRemovalServiceTests()
    {
        _harness = new AccountUseCaseHarness();
        _triage = new SmartTriageSettingsService(_settings);
        _access = new MailboxAccessPolicy(_settings, Storage, NullLogger<MailboxAccessPolicy>.Instance);
        _removal = Removal(_harness);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private TestStorage Storage => _harness.Mail.Storage;

    public async ValueTask DisposeAsync() => await _harness.DisposeAsync();

    [Fact]
    public async Task The_impact_counts_only_what_belongs_to_the_account()
    {
        (AccountId a, _) = await _harness.SeedPasswordAccountAsync("a@example.com");
        (AccountId b, _) = await _harness.SeedPasswordAccountAsync("b@example.org", host: "imap.example.org");
        await SeedAccountDataAsync(a, drafts: 2, queued: 1, scheduled: 1, rules: 2, snooze: true, reminder: true);
        await SeedAccountDataAsync(b, drafts: 1, queued: 2, scheduled: 0, rules: 1, snooze: false, reminder: false);
        _triage.Save(new SmartTriageAccountSettings(a, Enabled: true));
        _triage.Save(new SmartTriageAccountSettings(b, Enabled: false));
        _access.SetGrant(AiClientKind.Assistant, new MailboxGrant(MailboxAccessLevel.ReadOnly, [new AccountGrant(a, []), new AccountGrant(b, [])]));
        _access.SetGrant(AiClientKind.Mcp, new MailboxGrant(MailboxAccessLevel.ReadOnly, [new AccountGrant(b, [])]));

        AccountRemovalImpact? impact = await _removal.GetImpactAsync(a, Token);
        AccountRemovalImpact? other = await _removal.GetImpactAsync(b, Token);

        Assert.Equal(
            new AccountRemovalImpact(a, "Me", "a@example.com", IsLocalArchive: false, Drafts: 2, Outbox: 2, ScheduledOutbox: 1, LocalSchedules: 3, Rules: 2, SmartTriageEnabled: true, AssistantAccess: true, McpAccess: false, LocalArchiveMessages: 0),
            impact);
        Assert.Equal(
            new AccountRemovalImpact(b, "Me", "b@example.org", IsLocalArchive: false, Drafts: 1, Outbox: 2, ScheduledOutbox: 0, LocalSchedules: 0, Rules: 1, SmartTriageEnabled: false, AssistantAccess: true, McpAccess: true, LocalArchiveMessages: 0),
            other);
        Assert.Null(await _removal.GetImpactAsync(new AccountId(99), Token));
    }

    [Fact]
    public async Task Removing_account_a_deletes_its_schedules_and_per_account_settings_and_leaves_account_b_as_it_was()
    {
        (AccountId a, _) = await _harness.SeedPasswordAccountAsync("a@example.com");
        (AccountId b, _) = await _harness.SeedPasswordAccountAsync("b@example.org", host: "imap.example.org");
        await SeedAccountDataAsync(a, drafts: 1, queued: 1, scheduled: 1, rules: 1, snooze: true, reminder: true);
        await SeedAccountDataAsync(b, drafts: 1, queued: 0, scheduled: 1, rules: 1, snooze: true, reminder: true);
        _triage.Save(new SmartTriageAccountSettings(a, Enabled: true));
        _triage.Save(new SmartTriageAccountSettings(b, Enabled: true, DailyMessageLimit: 7));
        _access.SetGrant(AiClientKind.Assistant, new MailboxGrant(MailboxAccessLevel.Organize, [new AccountGrant(a, []), new AccountGrant(b, [new FolderId(5)])]));
        List<string> schedulesOfB = Schedules(b);
        AccountRemovalImpact? impactOfB = await _removal.GetImpactAsync(b, Token);

        AccountRemovalResult result = await _removal.RemoveAsync(a);

        Assert.True(result.Removed);
        Assert.Equal(0, _harness.Mail.Scalar<long>("SELECT count(*) FROM account WHERE id = @Id", new { Id = a.Value }));

        // 稍後處理的排程沒有隨帳號由資料庫刪除，這裡也一定不在了；B 的三個排程不變
        Assert.Equal(schedulesOfB, _harness.Mail.Query<string>("SELECT kind || ':' || owner_id || ':' || state FROM schedule ORDER BY id"));
        Assert.Equal(impactOfB, await _removal.GetImpactAsync(b, Token));

        Assert.Equal([b.Value], _triage.EnabledAccounts);
        Assert.Equal(7, _triage.ForAccount(b).DailyMessageLimit);
        AccountGrant grant = Assert.Single(_access.GetGrant(AiClientKind.Assistant).Accounts);
        Assert.Equal(new AccountGrant(b, [new FolderId(5)]).Account, grant.Account);
        Assert.Equal([new FolderId(5)], grant.ExcludedFolders);
        Assert.False((await _removal.RemoveAsync(a)).Removed);
    }

    [Fact]
    public async Task The_local_archive_account_shows_its_message_count_and_can_be_removed()
    {
        (AccountId server, _) = await _harness.SeedPasswordAccountAsync("a@example.com");
        StoredContent raw = await _harness.Content.WriteAsync(Encoding.UTF8.GetBytes("From: alice@example.com\r\nSubject: kept here only\r\n\r\nbody"), Token);
        StoredContent second = await _harness.Content.WriteAsync(Encoding.UTF8.GetBytes("From: alice@example.com\r\nSubject: another\r\n\r\nbody"), Token);
        AccountId archive = await _harness.Mail.WriteAsync(t =>
        {
            LocalArchiveAccount created = _harness.Mail.Store.EnsureLocalArchive(t, "Local archive", "Imported");
            _harness.Mail.Store.WriteArchiveMessage(t, created.Folder!.Value, TestMail.Message("<one@example.com>", subject: "kept here only"), raw.Hash.Value, PlacementFlagSet.Seen);
            _harness.Mail.Store.WriteArchiveMessage(t, created.Folder!.Value, TestMail.Message("<two@example.com>", subject: "another"), second.Hash.Value, PlacementFlagSet.None);
            return created.Account;
        });
        var removal = Removal(_harness, new LocalArchiveMessageCounter());

        AccountRemovalImpact? impact = await removal.GetImpactAsync(archive, Token);
        AccountRemovalImpact? serverImpact = await removal.GetImpactAsync(server, Token);
        AccountRemovalResult result = await removal.RemoveAsync(archive);

        Assert.NotNull(impact);
        Assert.True(impact.IsLocalArchive);
        Assert.Equal(string.Empty, impact.Address);
        Assert.Equal(2, impact.LocalArchiveMessages);
        Assert.False(serverImpact!.IsLocalArchive);
        Assert.Equal(0, serverImpact.LocalArchiveMessages);
        Assert.True(result.Removed);
        Assert.Null(result.Revocation);
        Assert.Equal(0, _harness.Mail.Scalar<long>("SELECT count(*) FROM message WHERE account_id = @Id", new { Id = archive.Value }));
        Assert.Equal(1, _harness.AccountCount());
        Assert.Contains($"stop:{archive.Value}:Removed", _harness.Sync.Calls);
    }

    [Fact]
    public async Task While_restored_data_is_on_hold_removing_an_oauth_account_does_not_revoke_and_still_deletes_everything_local()
    {
        await using var held = new AccountUseCaseHarness(new TestRestoreHold(held: true));
        await held.ImportGoogleClientAsync();
        AccountSetupResult added = await held.WithBrowserAsync(
            held.OAuth.Google,
            () => held.UseCases.AddOAuthAccountAsync(new OAuthAccountRequest(MailProviders.Google, "User"), cancellationToken: Token));
        AccountId account = added.Account!.Value;
        IReadOnlySet<SecretId> secrets = await held.Settings.ListSecretsAsync(account, Token);

        AccountRemovalResult result = await Removal(held).RemoveAsync(account);

        Assert.True(result.Removed);
        Assert.Null(result.Revocation);
        Assert.False(held.OAuth.Google.RefreshTokenRevoked);
        Assert.Equal(0, held.AccountCount());
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, held.Secrets.Values.Keys));
    }

    private AccountRemovalService Removal(AccountUseCaseHarness harness, LocalArchiveMessageCounter? localArchive = null) =>
        new(
            harness.UseCases,
            harness.Mail.Storage,
            harness.Mail.Storage,
            new AccountSettingsCleanup(harness.Mail.Storage, [_triage, _access], NullLogger<AccountSettingsCleanup>.Instance),
            _triage,
            _access,
            localArchive,
            NullLogger<AccountRemovalService>.Instance);

    /// <summary>這個帳號的排程（種類、擁有者與狀態），依識別碼排列。</summary>
    private List<string> Schedules(AccountId account) =>
        _harness.Mail.Query<string>(
            """
            SELECT s.kind || ':' || s.owner_id || ':' || s.state FROM schedule s
            WHERE (s.kind = 'send' AND s.owner_id IN (SELECT id FROM submission WHERE account_id = @Id))
               OR (s.kind = 'snooze' AND s.owner_id IN (SELECT thread_id FROM snooze WHERE account_id = @Id))
               OR (s.kind = 'reminder' AND s.owner_id IN (SELECT id FROM reminder WHERE account_id = @Id))
            ORDER BY s.id
            """,
            new { Id = account.Value });

    /// <summary>
    /// 在帳號中放入：編輯中的草稿（另有一個已捨棄的，不計入）、待送出與排程中的寄送（排程中的有寄送排程）、規則，
    /// 以及需要時一個稍後處理中的討論串與一個未回覆提醒（各有一個等待中的排程）。
    /// </summary>
    private async Task SeedAccountDataAsync(AccountId account, int drafts, int queued, int scheduled, int rules, bool snooze, bool reminder)
    {
        FolderId inbox = await _harness.Mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        StoredMessage message = await _harness.Mail.DeliverAsync(
            account,
            inbox,
            TestMail.Message($"<seed-{account.Value}@example.com>", subject: "seed"),
            uid: 1);
        await _harness.Mail.WriteAsync(t =>
        {
            var parameters = new { Account = account.Value, Thread = message.Thread.Value, Now = MailFixture.Start.ToUnixTimeMilliseconds() };
            for (int index = 0; index <= drafts; index++)
            {
                // 最後一個是已捨棄的草稿：不在編輯中
                t.Connection.Execute(
                    "INSERT INTO draft (account_id, kind, header_message_id, state, discarded_at, created_at, updated_at) VALUES (@Account, 'new', @Id, @State, CASE WHEN @State = 'discarded' THEN @Now END, @Now, @Now)",
                    new { parameters.Account, parameters.Now, Id = $"draft-{account.Value}-{index}@example.com", State = index < drafts ? "editing" : "discarded" },
                    t.Transaction);
            }

            for (int index = 0; index < queued + scheduled; index++)
            {
                string state = index < queued ? "queued" : "scheduled";
                long submission = t.Connection.ExecuteScalar<long>(
                    """
                    INSERT INTO submission (account_id, content_hash, size, envelope, header_message_id, identity_version, outgoing_version, is_delayed, state, copy_policy, created_at)
                    VALUES (@Account, @Hash, 10, '{"from":"me@example.com","recipients":["team@example.org"]}', @Id, 1, 1, @Delayed, @State, 'check_then_append', @Now)
                    RETURNING id
                    """,
                    new { parameters.Account, parameters.Now, Hash = new string('c', 64), Id = $"send-{account.Value}-{index}@example.com", Delayed = state == "scheduled" ? 1 : 0, State = state },
                    t.Transaction);
                if (state == "scheduled")
                {
                    t.Connection.Execute(
                        "INSERT INTO schedule (kind, owner_id, due_at, state, created_at) VALUES ('send', @Owner, @Now + 3600000, 'pending', @Now)",
                        new { Owner = submission, parameters.Now },
                        t.Transaction);
                }
            }

            for (int index = 0; index < rules; index++)
            {
                t.Connection.Execute(
                    """
                    INSERT INTO mail_rule (account_id, sort_order, name, enabled, match_mode, conditions, actions, stop_processing, created_at, modified_at)
                    VALUES (@Account, @Order, 'Newsletters', 1, 'all', '[{"field":"from","comparison":"contains","value":"news@example.com"}]', '[{"kind":"markRead"}]', 0, @Now, @Now)
                    """,
                    new { parameters.Account, parameters.Now, Order = index },
                    t.Transaction);
            }

            if (snooze)
            {
                t.Connection.Execute(
                    "INSERT INTO snooze (thread_id, account_id, state, wake_at, snoozed_at) VALUES (@Thread, @Account, 'snoozed', @Now + 7200000, @Now)",
                    parameters,
                    t.Transaction);
                t.Connection.Execute(
                    "INSERT INTO schedule (kind, owner_id, due_at, state, created_at) VALUES ('snooze', @Thread, @Now + 7200000, 'pending', @Now)",
                    parameters,
                    t.Transaction);
            }

            if (reminder)
            {
                long id = t.Connection.ExecuteScalar<long>(
                    "INSERT INTO reminder (thread_id, account_id, header_message_id, due_at, created_at) VALUES (@Thread, @Account, 'sent@example.com', @Now + 86400000, @Now) RETURNING id",
                    parameters,
                    t.Transaction);
                t.Connection.Execute(
                    "INSERT INTO schedule (kind, owner_id, due_at, state, created_at) VALUES ('reminder', @Owner, @Now + 86400000, 'pending', @Now)",
                    new { Owner = id, parameters.Now },
                    t.Transaction);
            }
        });
    }
}
