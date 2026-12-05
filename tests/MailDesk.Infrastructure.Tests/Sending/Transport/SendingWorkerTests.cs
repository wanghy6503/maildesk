using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.Transport;
using MailDesk.Infrastructure.Tests.Storage.Core;

namespace MailDesk.Infrastructure.Tests.Sending.Transport;

/// <summary>
/// 寄送工作者：啟動時先復原、同一帳號依序一次一筆、不同帳號同時進行；帳號需要重新授權、網路不可用時不開始；
/// 下次嘗試的時間到期後重試；驗證被拒依同步的規則等待後重試、用完時回報帳號；結果不明不再提交；關閉時的等待與中斷。
/// </summary>
public sealed class SendingWorkerTests : IAsyncDisposable
{
    private static readonly SubmissionError ServerBusy = new("Server", "MailFrom", "451 4.3.0");

    private readonly WorkerFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task Startup_marks_submissions_left_submitting_unknown_before_it_submits_anything()
    {
        AccountId account = await _fixture.AddAccountAsync("me@example.com");
        SubmissionId interrupted = await _fixture.SubmitAsync(account);
        Assert.IsType<SubmissionStarted>(await _fixture.Service.BeginAsync(interrupted, Token));
        SubmissionId queued = await _fixture.SubmitAsync(account);

        await _fixture.StartWorkerAsync();
        await _fixture.WaitForStateAsync(queued, "accepted");

        Assert.Equal("unknown", await _fixture.StateAsync(interrupted));
        Assert.Equal([queued], _fixture.Transport.Calls.Select(call => call.Id));
    }

    [Fact]
    public async Task Submissions_of_one_account_go_one_at_a_time_in_creation_order()
    {
        AccountId account = await _fixture.AddAccountAsync("me@example.com");
        SubmissionId first = await _fixture.SubmitAsync(account);
        SubmissionId second = await _fixture.SubmitAsync(account);
        SubmissionId third = await _fixture.SubmitAsync(account);
        TaskCompletionSource<SubmissionResult> release = _fixture.Transport.ThenBlock();

        await _fixture.StartWorkerAsync();
        await _fixture.Transport.WaitForCallsAsync(1);
        _fixture.Network.Set(true);
        await Eventually.Settle();
        Assert.Single(_fixture.Transport.Calls);

        release.SetResult(new SubmissionAccepted("2.0.0 Ok"));
        await _fixture.WaitForStateAsync(third, "accepted");

        Assert.Equal([first, second, third], _fixture.Transport.Calls.Select(call => call.Id));
        Assert.Equal(1, _fixture.Transport.MaxConcurrent);
    }

    [Fact]
    public async Task Different_accounts_submit_at_the_same_time()
    {
        AccountId one = await _fixture.AddAccountAsync("one@example.com");
        AccountId two = await _fixture.AddAccountAsync("two@example.org");
        SubmissionId first = await _fixture.SubmitAsync(one);
        SubmissionId second = await _fixture.SubmitAsync(two);
        TaskCompletionSource<SubmissionResult> releaseOne = _fixture.Transport.ThenBlock();
        TaskCompletionSource<SubmissionResult> releaseTwo = _fixture.Transport.ThenBlock();

        await _fixture.StartWorkerAsync();
        await _fixture.Transport.WaitForCallsAsync(2);

        Assert.Equal(2, _fixture.Transport.MaxConcurrent);
        Assert.Equal([one.Value, two.Value], _fixture.Transport.Calls.Select(call => call.Account.Value).Order());
        releaseOne.SetResult(new SubmissionAccepted(null));
        releaseTwo.SetResult(new SubmissionAccepted(null));
        await _fixture.WaitForStateAsync(first, "accepted");
        await _fixture.WaitForStateAsync(second, "accepted");
    }

    [Theory]
    [InlineData(AccountSyncState.NeedsReauthorization)]
    [InlineData(AccountSyncState.NeedsSetup)]
    public async Task An_account_waiting_for_the_user_does_not_start_until_it_recovers(AccountSyncState waiting)
    {
        AccountId account = await _fixture.AddAccountAsync("me@example.com");
        _fixture.Accounts.Publish(account, waiting);
        SubmissionId submission = await _fixture.SubmitAsync(account);

        await _fixture.StartWorkerAsync();
        await Eventually.Settle();
        Assert.Empty(_fixture.Transport.Calls);
        Assert.Equal("queued", await _fixture.StateAsync(submission));

        _fixture.Accounts.Publish(account, AccountSyncState.Connecting);
        await _fixture.WaitForStateAsync(submission, "accepted");
        Assert.Single(_fixture.Transport.Calls);
    }

    [Fact]
    public async Task Without_a_network_nothing_starts_until_the_network_returns()
    {
        AccountId account = await _fixture.AddAccountAsync("me@example.com");
        SubmissionId submission = await _fixture.SubmitAsync(account);
        _fixture.Network.Set(false);

        await _fixture.StartWorkerAsync();
        await Eventually.Settle();
        Assert.Empty(_fixture.Transport.Calls);

        _fixture.Network.Set(true);
        await _fixture.WaitForStateAsync(submission, "accepted");
    }

    [Fact]
    public async Task A_temporary_failure_is_tried_again_when_its_next_attempt_is_due()
    {
        AccountId account = await _fixture.AddAccountAsync("me@example.com");
        SubmissionId submission = await _fixture.SubmitAsync(account);
        _fixture.Transport.ThenReturn(new SubmissionRetryableFailure(ServerBusy));

        await _fixture.StartWorkerAsync();
        await Eventually.Async(async () => (await _fixture.AttemptsAsync(submission)).Attempts == 1, "the counted temporary failure");
        (long _, long? next) = await _fixture.AttemptsAsync(submission);
        Assert.Equal((WorkerFixture.Start + SubmissionRules.RetryDelay(1)).ToUnixTimeMilliseconds(), next);
        await Eventually.Settle();
        Assert.Single(_fixture.Transport.Calls);

        await Eventually.That(() => _fixture.Transport.Calls.Count == 2, "the retry", _fixture.Time, TimeSpan.FromSeconds(30));
        await _fixture.WaitForStateAsync(submission, "accepted");
    }

    [Fact]
    public async Task A_network_failure_while_the_system_is_offline_waits_for_the_network_without_counting_an_attempt()
    {
        AccountId account = await _fixture.AddAccountAsync("me@example.com");
        SubmissionId submission = await _fixture.SubmitAsync(account);
        _fixture.Transport.Then((_, _) =>
        {
            _fixture.Network.Set(false);
            return Task.FromResult<SubmissionResult>(new SubmissionRetryableFailure(new SubmissionError("Network", "Unreachable", "CONNECT NetworkUnreachable")));
        });

        await _fixture.StartWorkerAsync();
        await _fixture.Transport.WaitForCallsAsync(1);
        await Eventually.Settle();

        Assert.Equal("queued", await _fixture.StateAsync(submission));
        Assert.Equal((0, null), await _fixture.AttemptsAsync(submission));
        Assert.Single(_fixture.Transport.Calls);

        _fixture.Network.Set(true);
        await _fixture.WaitForStateAsync(submission, "accepted");
    }

    [Fact]
    public async Task A_rejected_password_waits_thirty_then_one_hundred_twenty_seconds_and_then_tells_the_account()
    {
        AccountId account = await _fixture.AddAccountAsync("me@example.com");
        SubmissionId submission = await _fixture.SubmitAsync(account);
        var rejected = new SubmissionAuthenticationFailure(new SubmissionError("Authentication", nameof(MailErrorReason.CredentialRejected), "535 5.7.8"));
        for (int i = 0; i < 3; i++)
        {
            _fixture.Transport.ThenReturn(rejected);
        }

        await _fixture.StartWorkerAsync();
        await _fixture.Transport.WaitForCallsAsync(1);
        await Eventually.Async(async () => await _fixture.StateAsync(submission) == "queued", "back to queued");
        _fixture.Time.Advance(TimeSpan.FromSeconds(29));
        await Eventually.Settle();
        Assert.Single(_fixture.Transport.Calls);

        await Eventually.That(() => _fixture.Transport.Calls.Count == 2, "the retry after 30 seconds", _fixture.Time, TimeSpan.FromSeconds(1));
        await Eventually.Async(async () => await _fixture.StateAsync(submission) == "queued", "back to queued");
        _fixture.Time.Advance(TimeSpan.FromSeconds(119));
        await Eventually.Settle();
        Assert.Equal(2, _fixture.Transport.Calls.Count);

        await Eventually.That(() => _fixture.Transport.Calls.Count == 3, "the retry after 120 seconds", _fixture.Time, TimeSpan.FromSeconds(1));
        await Eventually.That(() => _fixture.Reports.Count == 1, "the report to the account");

        // 寄送回到待送出而且不計次；之後不再嘗試，直到帳號進入需要重新授權並由使用者恢復
        (AccountId reportedAccount, MailError error) = Assert.Single(_fixture.Reports);
        Assert.Equal(account, reportedAccount);
        Assert.Equal(new MailError(MailErrorReason.CredentialRejected, "535 5.7.8"), error);
        await Eventually.Async(async () => await _fixture.StateAsync(submission) == "queued", "back to queued");
        Assert.Equal((0, null), await _fixture.AttemptsAsync(submission));
        _fixture.Time.Advance(TimeSpan.FromHours(1));
        await Eventually.Settle();
        Assert.Equal(3, _fixture.Transport.Calls.Count);

        _fixture.Accounts.Publish(account, AccountSyncState.NeedsReauthorization);
        _fixture.Accounts.Publish(account, AccountSyncState.Connecting);
        await _fixture.WaitForStateAsync(submission, "accepted");
        Assert.Equal(4, _fixture.Transport.Calls.Count);
    }

    [Fact]
    public async Task A_revoked_authorization_tells_the_account_at_once()
    {
        AccountId account = await _fixture.AddAccountAsync("me@example.com");
        SubmissionId submission = await _fixture.SubmitAsync(account);
        _fixture.Transport.ThenReturn(new SubmissionAuthenticationFailure(new SubmissionError("Authentication", nameof(MailErrorReason.AuthorizationRevoked), "invalid_grant")));

        await _fixture.StartWorkerAsync();
        await Eventually.That(() => _fixture.Reports.Count == 1, "the report to the account");

        Assert.Equal(new MailError(MailErrorReason.AuthorizationRevoked, "invalid_grant"), _fixture.Reports[0].Error);
        _fixture.Time.Advance(TimeSpan.FromHours(1));
        await Eventually.Settle();
        Assert.Single(_fixture.Transport.Calls);
        Assert.Equal("queued", await _fixture.StateAsync(submission));
    }

    [Fact]
    public async Task Unusable_connection_settings_do_not_start_the_submission()
    {
        AccountId account = await _fixture.AddAccountAsync("me@example.com");
        SubmissionId submission = await _fixture.SubmitAsync(account);
        _fixture.Settings.Status = AccountSettingsStatus.Unreadable;

        await _fixture.StartWorkerAsync();
        await Eventually.Settle();
        Assert.Empty(_fixture.Transport.Calls);
        Assert.Equal("queued", await _fixture.StateAsync(submission));

        // 帳號的同步同樣讀不到設定而進入需要設定；使用者重新設定之後恢復
        _fixture.Settings.Status = AccountSettingsStatus.Loaded;
        _fixture.Accounts.Publish(account, AccountSyncState.NeedsSetup);
        _fixture.Accounts.Publish(account, AccountSyncState.Connecting);
        await _fixture.WaitForStateAsync(submission, "accepted");
    }

    [Fact]
    public async Task An_unknown_outcome_is_never_submitted_again()
    {
        AccountId account = await _fixture.AddAccountAsync("me@example.com");
        SubmissionId submission = await _fixture.SubmitAsync(account);
        _fixture.Transport.ThenReturn(new SubmissionOutcomeUnknown(new SubmissionError("Network", "ConnectionLost", "MessageData disconnected")));

        await _fixture.StartWorkerAsync();
        await _fixture.WaitForStateAsync(submission, "unknown");

        // 各種喚醒都不會讓它再被提交
        _fixture.Network.Set(true);
        _fixture.Accounts.Publish(account, AccountSyncState.Synced);
        _fixture.Time.Advance(TimeSpan.FromHours(2));
        SubmissionId later = await _fixture.SubmitAsync(account);
        await _fixture.WaitForStateAsync(later, "accepted");
        await Eventually.Settle();

        Assert.Equal([submission, later], _fixture.Transport.Calls.Select(call => call.Id));
        Assert.Equal("unknown", await _fixture.StateAsync(submission));
    }

    [Fact]
    public async Task An_exception_from_the_transport_is_recorded_as_an_unknown_outcome()
    {
        AccountId account = await _fixture.AddAccountAsync("me@example.com");
        SubmissionId submission = await _fixture.SubmitAsync(account);
        _fixture.Transport.Then((_, _) => throw new InvalidOperationException("Broken transport."));

        await _fixture.StartWorkerAsync();
        await _fixture.WaitForStateAsync(submission, "unknown");

        OutboxEntry entry = Assert.Single(await new StorageSubmissionReader(_fixture.Reader, _fixture.Notifier, _fixture.Time).ListAsync(Token));
        Assert.Equal(new SubmissionError(null, SmtpSubmissionClassifier.UnexpectedReason, nameof(InvalidOperationException)), entry.LastError);
    }

    [Fact]
    public async Task Closing_waits_for_the_running_submission_to_finish()
    {
        AccountId account = await _fixture.AddAccountAsync("me@example.com");
        SubmissionId submission = await _fixture.SubmitAsync(account);
        SubmissionId next = await _fixture.SubmitAsync(account);
        TaskCompletionSource<SubmissionResult> release = _fixture.Transport.ThenBlock();
        SendingWorker worker = await _fixture.StartWorkerAsync();
        await _fixture.Transport.WaitForCallsAsync(1);

        Task stopping = worker.StopAsync(Token);
        _fixture.Time.Advance(SendingWorker.ShutdownGrace - TimeSpan.FromSeconds(1));
        await Eventually.Settle();
        Assert.False(stopping.IsCompleted);

        release.SetResult(new SubmissionAccepted("2.0.0 Ok"));
        await stopping.WaitAsync(StorageScratch.Timeout, Token);

        Assert.Equal("accepted", await _fixture.StateAsync(submission));
        Assert.Equal("queued", await _fixture.StateAsync(next));
        Assert.Single(_fixture.Transport.Calls);
    }

    [Fact]
    public async Task Closing_interrupts_a_submission_still_running_after_ten_seconds_and_the_next_start_marks_it_unknown()
    {
        AccountId account = await _fixture.AddAccountAsync("me@example.com");
        SubmissionId submission = await _fixture.SubmitAsync(account);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _fixture.Transport.Then(async (_, cancellationToken) =>
        {
            using CancellationTokenRegistration registration = cancellationToken.Register(cancelled.SetResult);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new SubmissionAccepted(null);
        });
        SendingWorker worker = await _fixture.StartWorkerAsync();
        await _fixture.Transport.WaitForCallsAsync(1);

        Task stopping = worker.StopAsync(Token);
        await Eventually.That(() => stopping.IsCompleted, "the interrupted shutdown", _fixture.Time, SendingWorker.ShutdownGrace);

        Assert.True(cancelled.Task.IsCompleted);
        Assert.Equal("submitting", await _fixture.StateAsync(submission));
        Assert.Equal(1, await _fixture.Service.RecoverInterruptedAsync(Token));
        Assert.Equal("unknown", await _fixture.StateAsync(submission));
    }
}
