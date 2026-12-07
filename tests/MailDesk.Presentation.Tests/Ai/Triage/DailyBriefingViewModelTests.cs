using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Triage;
using MailDesk.Presentation.Tests.Ai.Reading;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai.Triage;

/// <summary>每日簡報：按下才產生、檢視的就是送出的請求、串流與完成、沒有重點與尚未設定時的說明、取消與複製。</summary>
public sealed class DailyBriefingViewModelTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeDailyBriefing _briefing = new();
    private readonly FakeAvailability _availability = new();
    private readonly RecordingClipboard _clipboard = new();
    private readonly DailyBriefingViewModel _view;

    public DailyBriefingViewModelTests() =>
        _view = new DailyBriefingViewModel(new DailyBriefingServices(_briefing, _availability, _clipboard, new FixedTimeProvider(FixedTimeProvider.Thursday), new InlineSynchronizationContext()));

    public void Dispose()
    {
        _view.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public void Nothing_is_prepared_or_sent_until_the_user_asks()
    {
        Assert.Equal(DailyBriefingStatus.Idle, _view.Status);
        Assert.Empty(_briefing.Calls);
        Assert.True(_view.GenerateCommand.CanExecute(null));
    }

    [Fact]
    public async Task Generating_streams_the_briefing_and_shows_the_model_and_usage_when_done()
    {
        DailyBriefingRequest request = FakeDailyBriefing.Request(AiOutputLanguage.TraditionalChinese);
        FakeAiTask task = FakeDailyBriefing.NewTask(request);
        _briefing.NextTask = task;

        Task generating = _view.GenerateAsync();
        Assert.Equal(DailyBriefingStatus.Queued, _view.Status);
        task.Publish(task.Current with { State = AiTaskState.Running, Text = "## 需要處理", StartedAt = task.Current.CreatedAt });
        Assert.Equal("## 需要處理", _view.Text);
        Assert.True(_view.CancelCommand.CanExecute(null));
        task.Publish(task.Current with
        {
            State = AiTaskState.Completed,
            Text = "## 需要處理\n- 預算",
            FinishedAt = task.Current.CreatedAt,
            Usage = new AiUsageTotals(100, 20, 0.001m),
            Model = new AiTaskModel(new AiModelProfileId("profile"), 1, "local-model", "Local model", "local-model"),
        });
        await generating;

        Assert.Equal(["prepare zh-TW", "start"], _briefing.Calls);
        Assert.Equal(DailyBriefingStatus.Completed, _view.Status);
        Assert.Null(_view.StatusText);
        Assert.Equal("## 需要處理\n- 預算", _view.Text);
        Assert.Equal("模型：Local model　token：120　費用：US$0.001", _view.FooterText);

        _view.CopyCommand.Execute(null);
        Assert.Equal(["## 需要處理\n- 預算"], _clipboard.Texts);
    }

    [Fact]
    public async Task The_previewed_request_is_the_one_that_is_sent()
    {
        await _view.PreviewCommand.ExecuteAsync(null);
        Assert.True(_view.IsPreviewOpen);
        Assert.Contains("http://127.0.0.1:11434/v1/chat/completions", _view.PreviewText, StringComparison.Ordinal);
        Assert.Contains("gist: Budget due", _view.PreviewText, StringComparison.Ordinal);
        Assert.Equal("隱藏將送出的內容", _view.PreviewLabel);

        _briefing.NextTask = FakeDailyBriefing.NewTask(FakeDailyBriefing.Request(AiOutputLanguage.TraditionalChinese));
        Task generating = _view.GenerateAsync();
        _briefing.NextTask.Cancel();
        await generating;

        Assert.Equal(["prepare zh-TW", "start"], _briefing.Calls);
        Assert.Equal(DailyBriefingStatus.Cancelled, _view.Status);
    }

    [Fact]
    public async Task Without_highlights_today_the_briefing_explains_how_to_get_them()
    {
        _briefing.PrepareFailure = new DailyBriefingException(DailyBriefingProblem.NoHighlights);

        await _view.GenerateAsync();

        Assert.Equal(DailyBriefingStatus.Failed, _view.Status);
        Assert.StartsWith("今天還沒有任何重點。", _view.StatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("start", _briefing.Calls);
    }

    [Fact]
    public async Task A_failed_task_shows_the_reason()
    {
        DailyBriefingRequest request = FakeDailyBriefing.Request(AiOutputLanguage.TraditionalChinese);
        FakeAiTask task = FakeDailyBriefing.NewTask(request);
        _briefing.NextTask = task;

        Task generating = _view.GenerateAsync();
        task.Publish(task.Current with { State = AiTaskState.Failed, Failures = [new AiFailure(AiFailureReason.BudgetExceeded)], FinishedAt = task.Current.CreatedAt });
        await generating;

        Assert.Equal(DailyBriefingStatus.Failed, _view.Status);
        Assert.Equal(AiText.Failure(new AiFailure(AiFailureReason.BudgetExceeded), TimeProvider.System), _view.StatusText);
    }

    [Fact]
    public void Without_ai_the_briefing_cannot_be_generated_and_offers_to_set_up_ai()
    {
        _availability.IsConfigured = false;

        Assert.False(_view.GenerateCommand.CanExecute(null));
        Assert.Equal("尚未設定 AI", _view.UnavailableText);
        _view.SetUpCommand.Execute(null);
        Assert.Equal(["openSettings"], _availability.Calls);
    }
}
