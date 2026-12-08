using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.Sync;

namespace MailDesk.Infrastructure.Tests.Contacts.Sync;

/// <summary>
/// 同步的時機與錯誤：暫時錯誤的退避與 <c>Retry-After</c>（上限 1 小時）、連續失敗後列為需要處理、帳密被拒的兩次重試與需要重新登入、
/// 需要使用者處理的錯誤不自動重試、還原後的暫停與帳號停用時不同步也不送出，以及迴圈被新的待送出變更喚醒。
/// </summary>
public sealed class ContactSyncScheduleTests : IAsyncLifetime
{
    private readonly ContactSyncFixture _f = new();

    private static CancellationToken Token => ContactSyncFixture.Token;

    public async ValueTask InitializeAsync()
    {
        _f.Server.AddCollection("work", "Work");
        await _f.EnableAsync();
    }

    public ValueTask DisposeAsync() => _f.DisposeAsync();

    [Fact]
    public async Task Transient_errors_back_off_like_mail_sync_and_ask_for_attention_after_five_failures()
    {
        var waits = new List<TimeSpan>();
        ContactSyncStatus status = null!;
        for (int failure = 1; failure <= ContactSyncLimits.FailuresBeforeAttention; failure++)
        {
            _f.Server.NextFailure = new ContactSyncException(ContactSyncFailure.Unreachable);
            status = await _f.RoundAsync();
            waits.Add(status.NextAttemptAt!.Value - _f.Time.GetUtcNow());
            Assert.Equal(failure >= ContactSyncLimits.FailuresBeforeAttention, status.NeedsAttention);
        }

        // 退避的亂數固定為 0：5 秒 × 2^(n−1) 的一半
        Assert.Equal([2.5, 5, 10, 20, 40], waits.Select(wait => wait.TotalSeconds));
        Assert.Equal((ContactSyncState.Retrying, ContactSyncFailure.Unreachable, 5), (status.State, status.Failure, status.ConsecutiveFailures));

        ContactSyncStatus recovered = await _f.RoundAsync();
        Assert.Equal((ContactSyncState.Synced, 0, false), (recovered.State, recovered.ConsecutiveFailures, recovered.NeedsAttention));
    }

    [Theory]
    [InlineData(120, 120)]
    [InlineData(7200, 3600)]
    public async Task Retry_after_is_honoured_up_to_one_hour(int requestedSeconds, int expectedSeconds)
    {
        _f.Server.NextFailure = new ContactSyncException(ContactSyncFailure.ServerUnavailable) { StatusCode = 503, RetryAfter = TimeSpan.FromSeconds(requestedSeconds) };

        ContactSyncStatus status = await _f.RoundAsync();

        Assert.Equal(_f.Time.GetUtcNow() + TimeSpan.FromSeconds(expectedSeconds), status.NextAttemptAt);
    }

    [Fact]
    public async Task A_write_answered_with_retry_after_keeps_the_change_and_waits()
    {
        AddressBook book = await _f.BookAsync("Work");
        await _f.Book.CreateContactAsync(book.Id, new ContactCard { DisplayName = "Later" }, Token);
        _f.Server.ForcedWrites.Enqueue(new RemoteResult(RemoteOutcome.Transient) { StatusCode = 429, RetryAfter = TimeSpan.FromMinutes(10), Failure = ContactSyncFailure.ServerUnavailable });

        ContactSyncStatus status = await _f.RoundAsync();

        Assert.Equal((ContactSyncState.Retrying, 1), (status.State, status.PendingChanges));
        Assert.Equal(_f.Time.GetUtcNow() + TimeSpan.FromMinutes(10), status.NextAttemptAt);
        Assert.Equal("pending", _f.Storage.Connection.ExecuteScalar<string>("SELECT state FROM contact_change"));
    }

    [Fact]
    public async Task A_rejected_password_is_retried_after_30_and_120_seconds_and_then_needs_sign_in()
    {
        var statuses = new List<ContactSyncStatus>();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            _f.Server.NextFailure = new ContactSyncException(ContactSyncFailure.CredentialRejected) { StatusCode = 401 };
            statuses.Add(await _f.RoundAsync());
        }

        Assert.Equal(
            new (ContactSyncState, TimeSpan?)[] { (ContactSyncState.Retrying, TimeSpan.FromSeconds(30)), (ContactSyncState.Retrying, TimeSpan.FromSeconds(120)), (ContactSyncState.NeedsSignIn, null) },
            statuses.Select(status => (status.State, status.NextAttemptAt - _f.Time.GetUtcNow())));
        Assert.True(statuses[^1].NeedsAttention);
    }

    [Theory]
    [InlineData(ContactSyncFailure.CertificateUntrusted, false)]
    [InlineData(ContactSyncFailure.ServiceNotFound, true)]
    public async Task Other_failures_need_attention_and_only_those_the_user_must_fix_stop_automatic_retries(ContactSyncFailure failure, bool retriesLater)
    {
        _f.Server.NextFailure = new ContactSyncException(failure);

        ContactSyncStatus status = await _f.RoundAsync();

        Assert.Equal((ContactSyncState.Failed, failure, true), (status.State, status.Failure, status.NeedsAttention));
        Assert.Equal(retriesLater ? _f.Time.GetUtcNow() + ContactSyncLimits.Interval : null, status.NextAttemptAt);
    }

    [Fact]
    public async Task Unusable_account_settings_are_reported_without_connecting()
    {
        _f.Settings.Result = AccountSettingsReadResult.Unavailable(AccountSettingsStatus.Unreadable);

        ContactSyncStatus status = await _f.RoundAsync();

        Assert.Equal((ContactSyncState.Failed, ContactSyncFailure.AccountUnusable), (status.State, status.Failure));
        Assert.Equal(0, _f.Server.Sessions);
    }

    [Fact]
    public async Task Nothing_is_synced_or_sent_while_the_restored_profile_is_on_hold()
    {
        AddressBook book = await _f.BookAsync("Work");
        await _f.Book.CreateContactAsync(book.Id, new ContactCard { DisplayName = "Held" }, Token);
        _f.Hold.Hold();

        ContactSyncStatus held = await _f.RoundAsync();

        Assert.Equal(ContactSyncState.RestoreHeld, held.State);
        Assert.Equal(0, _f.Server.Sessions);
        Assert.Empty(_f.Server.Applied);
        await _f.Hold.ReleaseAsync(Token);
        Assert.Equal(ContactSyncState.Synced, (await _f.RoundAsync()).State);
        Assert.Single(_f.Server.Applied);
    }

    [Fact]
    public async Task A_disabled_account_keeps_its_contacts_read_only_and_does_not_sync()
    {
        FakeCollection work = _f.Server.Collections.Values.Single();
        _f.Server.Put(work, "a.vcf", ContactSyncFixture.Card("a", "Alice", "alice@example.com"));
        await _f.RoundAsync();
        int sessions = _f.Server.Sessions;
        _f.Storage.Connection.Execute("UPDATE account SET enabled = 0 WHERE id = 1");

        ContactSyncStatus status = await _f.RoundAsync();

        Assert.Equal(ContactSyncState.AccountDisabled, status.State);
        Assert.Equal(sessions, _f.Server.Sessions);
        AddressBook book = await _f.BookAsync("Work");
        Assert.Equal(AddressBookReadOnlyReason.AccountDisabled, book.ReadOnly);
        ContactEntry alice = await _f.ContactAsync("Alice");
        Assert.Equal(ContactReadOnlyReason.AddressBookReadOnly, alice.ReadOnly);
        ContactWriteException refused = await Assert.ThrowsAsync<ContactWriteException>(() => _f.Book.DeleteContactAsync(alice.Id, Token));
        Assert.Equal(ContactWriteRejection.AccountDisabled, refused.Reason);
    }

    [Fact]
    public async Task The_loop_syncs_on_start_and_again_as_soon_as_a_change_is_queued()
    {
        await _f.Sync.StartAsync(Token);
        await WaitUntilAsync(() => _f.Sync.StatusOf(ContactSyncFixture.Account) is { State: ContactSyncState.Synced, LastCompletedAt: not null });
        AddressBook book = await _f.BookAsync("Work");

        await _f.Book.CreateContactAsync(book.Id, new ContactCard { DisplayName = "Soon" }, Token);

        await WaitUntilAsync(() => _f.Server.Applied.Count == 1);
        await WaitUntilAsync(() => _f.Sync.StatusOf(ContactSyncFixture.Account) is { State: ContactSyncState.Synced, PendingChanges: 0 });
        await _f.Sync.StopAsync(Token);
        Assert.Equal(2, _f.Server.Sessions);
    }

    /// <summary>等到條件成立（背景的迴圈），最多 10 秒。</summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
        }
    }
}
