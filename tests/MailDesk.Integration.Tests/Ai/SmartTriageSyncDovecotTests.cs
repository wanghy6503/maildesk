using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Ai.Triage;
using MailDesk.Integration.Tests.MailKit;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailKit;

namespace MailDesk.Integration.Tests.Ai;

/// <summary>
/// 智慧整理在真實的 IMAP 伺服器上只排入新到達的郵件：初次同步的大量歷史郵件（跨過第一段回補）不排入；
/// 之後到達收件匣的郵件排入，自己寄出的郵件與草稿不排入。同步的寫入只記下一列，不執行任何 AI。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class SmartTriageSyncDovecotTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_mail_that_arrives_after_the_initial_sync_is_queued_for_smart_triage()
    {
        var settings = new SmartTriageSettingsService(new MemorySettingsStore());
        var recorder = new SmartTriageArrivalRecorder(settings, TimeProvider.System);
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture, participants: [recorder]);
        settings.Save(new SmartTriageAccountSettings(harness.AccountId, Enabled: true));
        await harness.Account.SeedAsync("INBOX", TestMessageBuilder.CreateMany(1000, firstSeed: 1), _cancellationToken);

        harness.StartActor();
        await harness.WaitForSyncedAsync();

        // 初次同步跨過第一段回補（750 個 UID）：一封都沒有排入
        Assert.Equal(0, (await harness.QueryAsync<long>("SELECT count(*) FROM ai_triage")).Single());

        await using (ImapSeeder seeder = await ImapSeeder.ConnectAsync(harness.Account, _cancellationToken))
        {
            await seeder.AppendAsync(
                "INBOX",
                [
                    new TestMessageBuilder(6001).WithFrom("Alice Example", "alice@example.com").WithMessageId("arrived@example.com").Build(),
                    new TestMessageBuilder(6002).WithFrom("Me", harness.Account.UserName).WithMessageId("mine@example.com").Build(),
                    new TestMessageBuilder(6003).WithFlags(MessageFlags.Draft).WithMessageId("draft@example.com").Build(),
                ],
                _cancellationToken);
        }

        await harness.SyncNowAsync();

        long arrived = (await harness.MessageIdOfAsync("arrived@example.com"))!.Value;
        Assert.Equal(
            [(arrived, "pending")],
            await harness.QueryAsync<(long, string)>("SELECT message_id, state FROM ai_triage"));
        await harness.AssertConsistentAsync();
    }

    /// <summary>記憶體中的設定檔。</summary>
    private sealed class MemorySettingsStore : ISettingsStore
    {
        private readonly Dictionary<string, object?> _sections = [];

        public SettingsRecovery? Recovery => null;

        public T Read<T>(string section, T defaultValue) => _sections.TryGetValue(section, out object? value) && value is T typed ? typed : defaultValue;

        public void Write<T>(string section, T value) => _sections[section] = value;
    }
}
