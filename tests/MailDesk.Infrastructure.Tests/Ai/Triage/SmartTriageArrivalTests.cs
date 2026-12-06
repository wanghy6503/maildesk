using MailDesk.Infrastructure.Protocols.Imap;

namespace MailDesk.Infrastructure.Tests.Ai.Triage;

/// <summary>
/// 哪些郵件排入智慧整理：只有啟用的帳號、同步的新郵件步驟在初次同步已完成的收件匣寫入、不是草稿、不是自己寄出的新郵件；
/// 未啟用時沒有任何任務、沒有任何外傳。同步的寫入只記一列，不等待 AI。
/// </summary>
public sealed class SmartTriageArrivalTests : IDisposable
{
    private readonly SmartTriageFixture _triage = new();

    public void Dispose() => _triage.Dispose();

    [Fact]
    public async Task An_account_that_has_not_enabled_smart_triage_gets_no_task_and_sends_nothing()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();

        TriageMessage message = await _triage.DeliverAsync(mailbox, "Quarterly plan", "Please review the plan by Friday.");
        int processed = await _triage.ProcessAsync();

        Assert.Null(_triage.Row(message));
        Assert.Equal(0, processed);
        Assert.Empty(_triage.Adapter.Calls);
        Assert.Equal(0L, _triage.Scalar<long>("SELECT count(*) FROM ai_task"));
    }

    [Fact]
    public async Task A_disabled_account_stays_silent_even_when_another_account_is_enabled()
    {
        _triage.AddLocalModel();
        TriageMailbox enabled = await _triage.MailboxAsync("me@example.com");
        TriageMailbox other = await _triage.MailboxAsync("other@example.org");
        _triage.Enable(enabled);

        TriageMessage message = await _triage.DeliverAsync(other, "Hello", "Nothing to see.");
        await _triage.ProcessAsync();

        Assert.Null(_triage.Row(message));
        Assert.Empty(_triage.Adapter.Calls);
    }

    [Fact]
    public async Task A_new_message_in_the_inbox_of_an_enabled_account_is_queued_once()
    {
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);

        TriageMessage message = await _triage.DeliverAsync(mailbox, "Hello", download: false);

        Assert.Equal(("pending", (string?)null, (string?)null), _triage.Row(message));
        Assert.Equal(SmartTriageFixture.Start.ToUnixTimeMilliseconds(), _triage.Scalar<long>("SELECT arrived_at FROM ai_triage"));
    }

    [Fact]
    public async Task Backfill_other_folders_drafts_and_mail_sent_by_the_account_are_not_queued()
    {
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);

        TriageMessage backfill = await _triage.DeliverAsync(mailbox, "Old mail", arrivals: false);
        TriageMessage filed = await _triage.DeliverAsync(mailbox, "Filed by the server", folder: mailbox.Projects);
        TriageMessage draft = await _triage.DeliverAsync(mailbox, "Draft", flags: ImapFlagSet.Draft);
        TriageMessage own = await _triage.DeliverAsync(mailbox, "Note to self", from: "ME@Example.COM");

        Assert.Null(_triage.Row(backfill));
        Assert.Null(_triage.Row(filed));
        Assert.Null(_triage.Row(draft));
        Assert.Null(_triage.Row(own));
    }

    [Fact]
    public async Task Writing_new_mail_does_not_wait_for_a_model_call_in_progress()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        var gate = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        _triage.Adapter.Enqueue(FakeAiAdapter.Gated(gate, started, """{"gist":"First","needsAction":"no","card":null}"""));
        await _triage.DeliverAsync(mailbox, "First", "First message.");

        Task<int> processing = _triage.ProcessAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), SmartTriageFixture.Token);
        TriageMessage second = await _triage.DeliverAsync(mailbox, "Second", "Second message.").WaitAsync(TimeSpan.FromSeconds(10), SmartTriageFixture.Token);

        Assert.False(processing.IsCompleted);
        Assert.Equal("pending", _triage.Row(second)?.State);
        gate.SetResult();
        _triage.Adapter.Default = SmartTriageFixture.Triaged("Second");
        Assert.Equal(2, await processing.WaitAsync(TimeSpan.FromSeconds(30), SmartTriageFixture.Token));
    }
}
