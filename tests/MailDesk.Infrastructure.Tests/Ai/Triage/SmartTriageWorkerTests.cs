using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Ai.Triage;

/// <summary>
/// 背景的處理：結構化標記優先（命中時不呼叫模型）、模型的結果經過確定性的後處理並寫入閘道的結果快取、
/// 每日的封數與費用上限（隔天恢復）、背景不詢問同意，以及清單與卡片的讀取不執行任何 AI。
/// </summary>
public sealed class SmartTriageWorkerTests : IDisposable
{
    private const string ParcelJsonLd =
        """
        <html><head><script type="application/ld+json">
        {"@context":"https://schema.org","@type":"ParcelDelivery","carrier":{"@type":"Organization","name":"Example Express"},
         "trackingNumber":"EX123456789TW","expectedArrivalUntil":"2026-12-18"}
        </script></head><body><p>Your parcel is on its way.</p></body></html>
        """;

    private readonly SmartTriageFixture _triage = new();

    public void Dispose() => _triage.Dispose();

    private static CancellationToken Token => SmartTriageFixture.Token;

    [Fact]
    public async Task A_new_message_is_triaged_once_with_background_priority_and_the_result_is_cached_with_the_message()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        _triage.Adapter.Default = SmartTriageFixture.Triaged("Alice asks for the budget review by Friday", "yes");
        TriageMessage message = await _triage.DeliverAsync(mailbox, "Budget review", "Could you review the BLUEBERRY budget by Friday?");

        Assert.Equal(1, await _triage.ProcessAsync());
        Assert.Equal(0, await _triage.ProcessAsync());

        FakeCall call = Assert.Single(_triage.Adapter.Calls);
        Assert.Contains("<email id=\"m1\">", SmartTriageFixture.UserText(call), StringComparison.Ordinal);
        Assert.Contains("BLUEBERRY", SmartTriageFixture.UserText(call), StringComparison.Ordinal);
        Assert.DoesNotContain("BLUEBERRY", call.Request.Instructions, StringComparison.Ordinal);
        Assert.Equal(("done", (string?)null, "Alice asks for the budget review by Friday"), _triage.Row(message));
        Assert.Equal("background", _triage.Scalar<string>("SELECT priority FROM ai_task"));
        Assert.Equal("smart_triage", _triage.Scalar<string>("SELECT action FROM ai_result"));
        Assert.Equal(message.Message.Value, _triage.Scalar<long>("SELECT message_id FROM ai_result_source"));

        // 不搬動、標記或刪除任何郵件：沒有任何操作，郵件仍是未讀、仍在收件匣
        Assert.Equal(0L, _triage.Scalar<long>("SELECT count(*) FROM operation"));
        Assert.Equal(1L, _triage.Scalar<long>("SELECT is_unread FROM message WHERE id = @id", new { id = message.Message.Value }));
        Assert.Equal(mailbox.Inbox.Value, _triage.Scalar<long>("SELECT folder_id FROM placement WHERE message_id = @id", new { id = message.Message.Value }));

        IReadOnlyDictionary<ThreadId, SmartTriageResult> rows = await _triage.Triage.FindLatestAsync([message.Thread], Token);
        SmartTriageResult result = rows[message.Thread];
        Assert.Equal(SmartTriageOrigin.Model, result.Origin);
        Assert.Equal(AiNeedsAction.Yes, result.NeedsAction);
        Assert.Null(result.Card);
    }

    [Fact]
    public async Task A_message_with_json_ld_gets_its_card_without_calling_the_model()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        TriageMessage message = await _triage.DeliverAsync(mailbox, "Your parcel", html: ParcelJsonLd);

        Assert.Equal(1, await _triage.ProcessAsync());

        Assert.Empty(_triage.Adapter.Calls);
        Assert.Equal(0L, _triage.Scalar<long>("SELECT count(*) FROM ai_task"));
        Assert.Equal(0L, _triage.Scalar<long>("SELECT count(*) FROM ai_triage_day"));
        SmartTriageResult? card = await _triage.Triage.FindCardAsync(message.Thread, Token);
        Assert.NotNull(card);
        Assert.Equal(SmartTriageOrigin.Markup, card.Origin);
        Assert.Equal(AiNeedsAction.No, card.NeedsAction);
        Assert.Null(card.Gist);
        Assert.Equal(
            new SmartTriageCard(SmartTriageCardKind.Parcel) { Carrier = "Example Express", TrackingNumber = "EX123456789TW", ExpectedDelivery = new DateOnly(2026, 12, 18) },
            card.Card);
    }

    [Fact]
    public async Task Card_values_from_the_model_that_are_not_in_the_message_are_dropped_and_amounts_and_dates_are_filtered()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        _triage.Adapter.Default = SmartTriageFixture.Triaged(
            "Receipt for order 4417",
            "no",
            """{"kind":"receipt","carrier":"Ghost Carrier","trackingNumber":null,"expectedDelivery":null,"merchant":"Imaginary Shop","amount":"4417","date":"next month","reservationType":null,"time":null,"location":null}""");
        TriageMessage first = await _triage.DeliverAsync(mailbox, "Order 4417", "Thanks for shopping at Example Mart. Order 4417 was charged NT$1,280 on 12/14.");
        await _triage.ProcessAsync();

        Assert.Equal("done", _triage.Row(first)?.State);
        Assert.Null((await _triage.Triage.FindCardAsync(first.Thread, Token))?.Card);

        _triage.Adapter.Default = SmartTriageFixture.Triaged(
            "Receipt from Example Mart",
            "no",
            """{"kind":"receipt","carrier":"Example Express","trackingNumber":null,"expectedDelivery":null,"merchant":"Example Mart","amount":"NT$1,280","date":"12/14","reservationType":null,"time":null,"location":null}""");
        TriageMessage second = await _triage.DeliverAsync(mailbox, "Order 4418", "Thanks for shopping at Example Mart. Order 4418 was charged NT$1,280 on 12/14. Shipped by Example Express.");
        await _triage.ProcessAsync();

        SmartTriageCard? card = (await _triage.Triage.FindCardAsync(second.Thread, Token))?.Card;
        Assert.Equal(new SmartTriageCard(SmartTriageCardKind.Receipt) { Merchant = "Example Mart", Amount = "NT$1,280", Date = new DateOnly(2026, 12, 14) }, card);
    }

    [Fact]
    public async Task The_daily_message_limit_stops_processing_for_the_day_and_the_next_day_resumes()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox, dailyMessageLimit: 2);
        _triage.Adapter.Default = SmartTriageFixture.Triaged("Gist");
        TriageMessage[] today = [
            await _triage.DeliverAsync(mailbox, "One", "One."),
            await _triage.DeliverAsync(mailbox, "Two", "Two."),
            await _triage.DeliverAsync(mailbox, "Three", "Three.")];

        await _triage.ProcessAsync();

        Assert.Equal(2, _triage.Adapter.Calls.Count);
        Assert.Equal(("skipped", "budget", (string?)null), _triage.Row(today[2]));
        SmartTriageDay day = Assert.Single(await _triage.Triage.GetTodayAsync(Token));
        Assert.Equal((2, SmartTriageStop.MessageLimit), (day.Messages, day.Stopped));

        TriageMessage later = await _triage.DeliverAsync(mailbox, "Four", "Four.");
        await _triage.ProcessAsync();
        Assert.Equal(("skipped", "budget", (string?)null), _triage.Row(later));
        Assert.Equal(2, _triage.Adapter.Calls.Count);

        _triage.Clock.Set(SmartTriageFixture.Start.AddDays(1));
        TriageMessage tomorrow = await _triage.DeliverAsync(mailbox, "Five", "Five.");
        await _triage.ProcessAsync();

        Assert.Equal("done", _triage.Row(tomorrow)?.State);
        Assert.Equal(3, _triage.Adapter.Calls.Count);
        SmartTriageDay next = Assert.Single(await _triage.Triage.GetTodayAsync(Token));
        Assert.Equal((new DateOnly(2026, 12, 16), 1, (SmartTriageStop?)null), (next.Day, next.Messages, next.Stopped));
    }

    [Fact]
    public async Task The_daily_cost_limit_stops_processing_once_the_known_cost_reaches_it()
    {
        // 每百萬 token 1 美元：每封郵件回報 1,000,000 個輸入 token，費用是 1 美元
        _triage.AddLocalModel(inputPrice: 1m, outputPrice: 1m);
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox, dailyCostLimit: 1.5m);
        _triage.Adapter.Default = SmartTriageFixture.Triaged("Gist", usage: new AiUsage(1_000_000, 0));
        TriageMessage[] messages = [
            await _triage.DeliverAsync(mailbox, "One", "One."),
            await _triage.DeliverAsync(mailbox, "Two", "Two."),
            await _triage.DeliverAsync(mailbox, "Three", "Three.")];

        await _triage.ProcessAsync();

        Assert.Equal(2, _triage.Adapter.Calls.Count);
        Assert.Equal(("skipped", "budget", (string?)null), _triage.Row(messages[2]));
        SmartTriageDay day = Assert.Single(await _triage.Triage.GetTodayAsync(Token));
        Assert.Equal((2, 2m, SmartTriageStop.CostLimit), (day.Messages, day.CostUsd, day.Stopped));
    }

    [Fact]
    public async Task A_remote_provider_without_consent_is_not_asked_in_the_background_and_nothing_is_sent()
    {
        _triage.AddRemoteModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        TriageMessage message = await _triage.DeliverAsync(mailbox, "Hello", "Hello there.");

        await _triage.ProcessAsync();

        Assert.Empty(_triage.Consent.Requests);
        Assert.Empty(_triage.Adapter.Calls);
        Assert.Equal(("skipped", "consent", (string?)null), _triage.Row(message));
        Assert.Equal(SmartTriageBlock.ConsentRequired, Assert.Single(await _triage.Triage.GetTodayAsync(Token)).Blocked);
    }

    [Fact]
    public async Task A_message_still_pending_when_the_account_is_disabled_is_skipped_without_sending()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        TriageMessage message = await _triage.DeliverAsync(mailbox, "Hello", "Hello there.");

        _triage.Enable(mailbox, enabled: false);
        await _triage.ProcessAsync();

        Assert.Empty(_triage.Adapter.Calls);
        Assert.Equal(("skipped", "disabled", (string?)null), _triage.Row(message));
    }

    [Fact]
    public async Task A_message_waits_for_its_body_and_is_skipped_when_the_body_never_arrives()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        _triage.Adapter.Default = SmartTriageFixture.Triaged("Gist");
        TriageMessage waiting = await _triage.DeliverAsync(mailbox, "Later", download: false);
        TriageMessage missing = await _triage.DeliverAsync(mailbox, "Never", download: false);

        Assert.Equal(0, await _triage.ProcessAsync());
        await _triage.DownloadAsync(waiting.Message, "Now it is here.");
        Assert.Equal(1, await _triage.ProcessAsync());
        _triage.Clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal(1, await _triage.ProcessAsync());

        Assert.Equal("done", _triage.Row(waiting)?.State);
        Assert.Equal(("skipped", "noBody", (string?)null), _triage.Row(missing));
        Assert.Single(_triage.Adapter.Calls);
    }

    [Fact]
    public async Task Clearing_the_ai_cache_also_clears_the_gists_and_cards_that_came_from_the_model()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        _triage.Adapter.Default = SmartTriageFixture.Triaged("Gist");
        TriageMessage fromModel = await _triage.DeliverAsync(mailbox, "Hello", "Hello there.");
        TriageMessage fromMarkup = await _triage.DeliverAsync(mailbox, "Your parcel", html: ParcelJsonLd);
        await _triage.ProcessAsync();

        await _triage.Gateway.ClearCacheAsync(Token);

        Assert.Equal(("skipped", "cleared", (string?)null), _triage.Row(fromModel));
        IReadOnlyDictionary<ThreadId, SmartTriageResult> rows = await _triage.Triage.FindLatestAsync([fromModel.Thread, fromMarkup.Thread], Token);
        Assert.Equal([fromMarkup.Thread], rows.Keys);
    }

    [Fact]
    public async Task Results_are_deleted_with_the_message()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        _triage.Adapter.Default = SmartTriageFixture.Triaged("Gist");
        TriageMessage message = await _triage.DeliverAsync(mailbox, "Hello", "Hello there.");
        await _triage.ProcessAsync();

        await _triage.WriteAsync(t => _triage.Store.DeleteAccount(t, mailbox.Account));

        Assert.Equal(0L, _triage.Scalar<long>("SELECT count(*) FROM ai_triage"));
        Assert.Equal(0L, _triage.Scalar<long>("SELECT count(*) FROM ai_triage_day"));
        Assert.Equal(0L, _triage.Scalar<long>("SELECT count(*) FROM ai_result"));
        Assert.Empty(await _triage.Triage.FindLatestAsync([message.Thread], Token));
    }

    [Fact]
    public async Task The_list_hint_is_dropped_once_a_later_message_follows_the_triaged_one()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        _triage.Adapter.Default = SmartTriageFixture.Triaged("Please confirm the venue", "yes");
        TriageMessage message = await _triage.DeliverAsync(mailbox, "Venue", "Please confirm the venue.");
        await _triage.ProcessAsync();
        Assert.Equal(AiNeedsAction.Yes, (await _triage.Triage.FindLatestAsync([message.Thread], Token))[message.Thread].NeedsAction);

        _triage.Clock.Advance(TimeSpan.FromMinutes(5));
        await _triage.WriteAsync(t =>
        {
            StoredMessage reply = _triage.Store.WriteMessage(t, mailbox.Account, Reply(message));
            _triage.Store.UpsertPlacement(t, reply.Id, mailbox.Inbox, 1, 900, PlacementFlagSet.Seen);
            return reply;
        });
        Assert.Equal(2L, _triage.Scalar<long>("SELECT count(*) FROM message WHERE thread_id = @thread", new { thread = message.Thread.Value }));

        SmartTriageResult result = (await _triage.Triage.FindLatestAsync([message.Thread], Token))[message.Thread];
        Assert.Equal(("Please confirm the venue", AiNeedsAction.No), (result.Gist, result.NeedsAction));
    }

    [Fact]
    public async Task Reading_the_list_and_the_card_never_starts_an_ai_task()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        TriageMessage message = await _triage.DeliverAsync(mailbox, "Your parcel", html: ParcelJsonLd);
        TriageMessage pending = await _triage.DeliverAsync(mailbox, "Not processed yet", "Hello.");

        await _triage.Triage.FindLatestAsync([message.Thread, pending.Thread], Token);
        await _triage.Triage.FindCardAsync(message.Thread, Token);
        await _triage.Triage.GetTodayAsync(Token);

        Assert.Empty(_triage.Adapter.Calls);
        Assert.Equal(0L, _triage.Scalar<long>("SELECT count(*) FROM ai_task"));
        Assert.Equal("pending", _triage.Row(pending)?.State);
    }

    [Fact]
    public async Task The_background_service_processes_new_mail_once_its_body_is_written()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        _triage.Adapter.Default = SmartTriageFixture.Triaged("Gist");
        var changed = new TaskCompletionSource<SmartTriageResultsChangedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        _triage.Triage.ResultsChanged += (_, e) => changed.TrySetResult(e);
        await _triage.Worker.StartAsync(Token);
        try
        {
            TriageMessage message = await _triage.DeliverAsync(mailbox, "Hello", "Hello there.");

            SmartTriageResultsChangedEventArgs e = await changed.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);
            Assert.Equal([message.Thread], e.Threads);
            Assert.Equal("done", _triage.Row(message)?.State);
        }
        finally
        {
            await _triage.Worker.StopAsync(Token);
        }
    }

    [Fact]
    public async Task Stopping_cancels_the_call_in_progress_and_leaves_the_message_for_the_next_start()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        var started = new TaskCompletionSource();
        _triage.Adapter.Default = FakeAiAdapter.Gated(new TaskCompletionSource(), started);
        TriageMessage message = await _triage.DeliverAsync(mailbox, "Hello", "Hello there.");
        await _triage.Worker.StartAsync(Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), Token);

        await _triage.Worker.StopAsync(Token).WaitAsync(TimeSpan.FromSeconds(30), Token);

        Assert.Equal("pending", _triage.Row(message)?.State);
        Assert.Equal("cancelled", _triage.Scalar<string>("SELECT state FROM ai_task"));
    }
    /// <summary>回覆同一個討論串的郵件（以 In-Reply-To 歸入）。</summary>
    private IncomingMessage Reply(TriageMessage message)
    {
        string header = _triage.Scalar<string>("SELECT header_message_id FROM message WHERE id = @id", new { id = message.Message.Value });
        return TestMail.Message(
            "<reply@example.com>",
            subject: "Re: Venue",
            from: "me@example.com",
            to: ["alice@example.com"],
            date: _triage.Clock.GetUtcNow(),
            received: _triage.Clock.GetUtcNow(),
            inReplyTo: [header]);
    }
}
