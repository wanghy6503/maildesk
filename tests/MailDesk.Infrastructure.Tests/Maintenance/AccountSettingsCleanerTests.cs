using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Infrastructure.Ai.Access;
using MailDesk.Infrastructure.Ai.Triage;
using MailDesk.Infrastructure.Maintenance;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Tests.Conversion;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Maintenance;

/// <summary>
/// 逐帳號設定的清理者：智慧整理與信箱存取授權只移除已不存在的帳號、其他帳號與全域的值不變、沒有要移除的項目時不寫入，
/// 經由擁有者清理之後擁有者的下一次保存不會把移除的帳號寫回；以及以資料庫中的帳號為準呼叫所有清理者的流程。
/// </summary>
public sealed class AccountSettingsCleanerTests : IDisposable
{
    private static readonly AccountId A = new(1);
    private static readonly AccountId B = new(2);
    private static readonly AccountId C = new(3);

    private readonly MemorySettingsStore _settings = new();
    private readonly MailFixture _mail = new();

    public void Dispose() => _mail.Dispose();

    [Fact]
    public void Smart_triage_forgets_only_the_accounts_that_no_longer_exist_and_a_later_save_does_not_bring_them_back()
    {
        var triage = new SmartTriageSettingsService(_settings);
        triage.Save(new SmartTriageAccountSettings(A, Enabled: true, DailyMessageLimit: 30, DailyCostLimit: 0.5m));
        triage.Save(new SmartTriageAccountSettings(B, Enabled: true, DailyMessageLimit: 40, DailyCostLimit: null));
        int changed = 0;
        triage.Changed += (_, _) => changed++;

        triage.RetainOnly(new HashSet<AccountId> { B, C });

        Assert.Equal(1, changed);
        Assert.False(triage.ForAccount(A).Enabled);
        Assert.Equal(new SmartTriageAccountSettings(B, true, 40, null), triage.ForAccount(B));
        Assert.Equal([B.Value], triage.EnabledAccounts);

        // 擁有者在記憶體中的設定已經更新：之後保存另一個帳號不會把 A 寫回設定檔
        triage.Save(new SmartTriageAccountSettings(C, Enabled: true, DailyMessageLimit: 10, DailyCostLimit: null));
        var reloaded = new SmartTriageSettingsService(_settings);
        Assert.Equal([B.Value, C.Value], reloaded.EnabledAccounts);
        Assert.False(reloaded.ForAccount(A).Enabled);
        Assert.DoesNotContain("\"account\":1,", _settings.Raw(SmartTriageSettingsService.SectionName), StringComparison.Ordinal);
    }

    [Fact]
    public void Smart_triage_does_not_write_or_notify_when_every_account_still_exists()
    {
        var triage = new SmartTriageSettingsService(_settings);
        triage.Save(new SmartTriageAccountSettings(A, Enabled: true, DailyMessageLimit: 30, DailyCostLimit: null));
        string? before = _settings.Raw(SmartTriageSettingsService.SectionName);
        int writes = _settings.Writes;
        int changed = 0;
        triage.Changed += (_, _) => changed++;

        triage.RetainOnly(new HashSet<AccountId> { A, B });
        new SmartTriageSettingsService(new MemorySettingsStore()).RetainOnly(new HashSet<AccountId>());

        Assert.Equal(writes, _settings.Writes);
        Assert.Equal(before, _settings.Raw(SmartTriageSettingsService.SectionName));
        Assert.Equal(0, changed);
    }

    [Fact]
    public void Mailbox_access_removes_the_missing_account_from_both_clients_and_keeps_the_level_and_the_other_exclusions()
    {
        var policy = new MailboxAccessPolicy(_settings, _mail.Storage, NullLogger<MailboxAccessPolicy>.Instance);
        var excludedOfB = new List<FolderId> { new(21), new(22) };
        policy.SetGrant(AiClientKind.Assistant, new MailboxGrant(MailboxAccessLevel.Organize, [new AccountGrant(A, [new FolderId(11)]), new AccountGrant(B, excludedOfB)]));
        policy.SetGrant(AiClientKind.Mcp, new MailboxGrant(MailboxAccessLevel.Send, [new AccountGrant(A, [])]));

        policy.RetainOnly(new HashSet<AccountId> { B });

        MailboxGrant assistant = policy.GetGrant(AiClientKind.Assistant);
        Assert.Equal(MailboxAccessLevel.Organize, assistant.Level);
        AccountGrant remaining = Assert.Single(assistant.Accounts);
        Assert.Equal(B, remaining.Account);
        Assert.Equal(excludedOfB, remaining.ExcludedFolders);
        MailboxGrant mcp = policy.GetGrant(AiClientKind.Mcp);
        Assert.Equal(MailboxAccessLevel.Send, mcp.Level);
        Assert.Empty(mcp.Accounts);
    }

    [Fact]
    public void Mailbox_access_leaves_an_unreadable_grant_and_unchanged_grants_alone_without_writing()
    {
        var policy = new MailboxAccessPolicy(_settings, _mail.Storage, NullLogger<MailboxAccessPolicy>.Instance);
        const string Unreadable = """{"assistant":{"level":"everything","accounts":[{"account":1,"excludedFolders":[]}]},"mcp":{"level":"readOnly","accounts":[{"account":2,"excludedFolders":[]}]}}""";
        _settings.Put(MailboxAccessPolicy.SectionName, Unreadable);
        int writes = _settings.Writes;

        // 助手的授權無法解讀（一律不開放任何帳號），MCP 的帳號都還存在：兩者都不改寫
        policy.RetainOnly(new HashSet<AccountId> { B });

        Assert.Equal(writes, _settings.Writes);
        Assert.Equal(Unreadable, _settings.Raw(MailboxAccessPolicy.SectionName));
    }

    [Fact]
    public async Task The_cleanup_keeps_the_accounts_in_the_database_for_every_cleaner_and_one_failing_cleaner_does_not_stop_the_others()
    {
        AccountId first = await _mail.AddAccountAsync("first@example.com");
        AccountId second = await _mail.AddAccountAsync("second@example.org");
        var failing = new RecordingCleaner { Fail = true };
        var recording = new RecordingCleaner();
        var cleanup = new AccountSettingsCleanup(_mail.Storage, [failing, recording], NullLogger<AccountSettingsCleanup>.Instance);

        int failed = await cleanup.CleanUpAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, failed);
        Assert.Equal(new HashSet<AccountId> { first, second }, Assert.Single(recording.Calls));
        Assert.Single(failing.Calls);
    }

    [Fact]
    public async Task The_cleanup_calls_no_cleaner_when_the_accounts_cannot_be_read()
    {
        var recording = new RecordingCleaner();
        var cleanup = new AccountSettingsCleanup(new FailingReader(), [recording], NullLogger<AccountSettingsCleanup>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => cleanup.CleanUpAsync(TestContext.Current.CancellationToken));

        Assert.Empty(recording.Calls);
    }

    [Fact]
    public async Task The_startup_cleanup_removes_the_settings_of_accounts_that_are_gone_and_keeps_the_others()
    {
        AccountId kept = await _mail.AddAccountAsync("kept@example.com");
        var triage = new SmartTriageSettingsService(_settings);
        triage.Save(new SmartTriageAccountSettings(kept, Enabled: true, DailyMessageLimit: 20, DailyCostLimit: null));

        // 郵件資料庫重新建立之前留下的設定：識別碼 9 已經不存在
        triage.Save(new SmartTriageAccountSettings(new AccountId(9), Enabled: true, DailyMessageLimit: 20, DailyCostLimit: null));
        var cleanup = new AccountSettingsCleanup(_mail.Storage, [triage], NullLogger<AccountSettingsCleanup>.Instance);
        using var service = new AccountSettingsStartupCleanup(cleanup, NullLogger<AccountSettingsStartupCleanup>.Instance);
        var done = new TaskCompletionSource();
        triage.Changed += (_, _) => done.TrySetResult();

        await service.StartAsync(TestContext.Current.CancellationToken);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await service.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal([kept.Value], triage.EnabledAccounts);
    }

    /// <summary>讀取一律失敗，例如資料庫無法開啟。</summary>
    private sealed class FailingReader : IStorageReader
    {
        public Task<T> ReadAsync<T>(Func<SqliteConnection, SqliteTransaction, T> query, CancellationToken cancellationToken = default) =>
            Task.FromException<T>(new InvalidOperationException("The database cannot be opened."));
    }

    private sealed class RecordingCleaner : IAccountSettingsCleaner
    {
        public bool Fail { get; init; }

        public List<IReadOnlySet<AccountId>> Calls { get; } = [];

        public void RetainOnly(IReadOnlySet<AccountId> existingAccounts)
        {
            Calls.Add(existingAccounts);
            if (Fail)
            {
                throw new IOException("The settings file is locked.");
            }
        }
    }
}
