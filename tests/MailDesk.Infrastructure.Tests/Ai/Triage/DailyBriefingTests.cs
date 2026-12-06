using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;

namespace MailDesk.Infrastructure.Tests.Ai.Triage;

/// <summary>每日簡報：只送今天的重點（不送內文），預覽就是送出的請求，沒有重點時說明原因。</summary>
public sealed class DailyBriefingTests : IDisposable
{
    private readonly SmartTriageFixture _triage = new();

    public void Dispose() => _triage.Dispose();

    private static CancellationToken Token => SmartTriageFixture.Token;

    [Fact]
    public async Task The_briefing_sends_only_todays_gists_and_the_preview_is_what_is_sent()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        _triage.Adapter.Enqueue(
            SmartTriageFixture.Triaged("Alice needs the budget by Friday", "yes"),
            SmartTriageFixture.Triaged("Weekly newsletter about gardening", "no"));
        await _triage.DeliverAsync(mailbox, "Budget", "SECRET-BODY-ONE: please send the budget by Friday.");
        await _triage.DeliverAsync(mailbox, "Newsletter", "SECRET-BODY-TWO: tulips and roses.");
        await _triage.ProcessAsync();
        _triage.Adapter.Default = FakeAiAdapter.Reply("## Needs your action\n- Budget for Alice");

        DailyBriefingRequest request = await _triage.Briefing.PrepareAsync(AiOutputLanguage.English, Token);
        string previewed = Assert.Single(request.Preview.Segments).Text;
        IAiTask task = await _triage.Briefing.StartAsync(request, Token);
        AiTaskSnapshot final = await task.Completion.WaitAsync(Token);

        Assert.Equal(AiTaskState.Completed, final.State);
        Assert.Equal("## Needs your action\n- Budget for Alice", final.Text);
        Assert.Equal(2, request.Highlights);
        Assert.Equal(AiOutboundContent.Highlights, request.Definition.Content);
        FakeCall call = _triage.Adapter.Calls[^1];
        Assert.Equal(previewed, AiPreviewSegment.Render(call.Request));
        string sent = SmartTriageFixture.UserText(call);
        Assert.Contains("Alice needs the budget by Friday", sent, StringComparison.Ordinal);
        Assert.Contains("needsAction: yes", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-BODY", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-BODY", call.Request.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("alice@example.com", sent, StringComparison.Ordinal);

        // 兩則重點各自的結果在快取中；簡報沒有郵件來源，不寫入快取
        Assert.Equal(2L, _triage.Scalar<long>("SELECT count(*) FROM ai_result"));
    }

    [Fact]
    public async Task Gists_from_earlier_days_are_not_part_of_the_briefing()
    {
        _triage.AddLocalModel();
        TriageMailbox mailbox = await _triage.MailboxAsync();
        _triage.Enable(mailbox);
        _triage.Adapter.Default = SmartTriageFixture.Triaged("Yesterday's news");
        await _triage.DeliverAsync(mailbox, "Old", "Old news.");
        await _triage.ProcessAsync();

        _triage.Clock.Set(SmartTriageFixture.Start.AddDays(1));

        DailyBriefingException problem = await Assert.ThrowsAsync<DailyBriefingException>(() => _triage.Briefing.PrepareAsync(AiOutputLanguage.English, Token));
        Assert.Equal(DailyBriefingProblem.NoHighlights, problem.Problem);
    }

    [Fact]
    public async Task Without_ai_configured_the_briefing_reports_that_ai_is_not_set_up()
    {
        AiGatewayException problem = await Assert.ThrowsAsync<AiGatewayException>(() => _triage.Briefing.PrepareAsync(AiOutputLanguage.English, Token));

        Assert.Equal(AiFailureReason.NotConfigured, problem.Failure.Reason);
    }
}
