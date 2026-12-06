using MailDesk.Core.Ai;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai;

/// <summary>外傳同意的對話框：說明主機、模型與內容種類；「允許」與「取消」的結果；任務取消時關閉。</summary>
public sealed class AiConsentPromptTests : IDisposable
{
    private static readonly AiConsentRequest Request = new(
        AiProviderId.New(),
        "Example AI",
        "ai.example.com",
        "example-model-1",
        "Example Model",
        AiAction.Summarize,
        AiOutboundContent.MessageText | AiOutboundContent.UserText,
        EachSend: false);

    private readonly CultureScope _culture = CultureScope.Chinese();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task Allow_returns_allow_after_showing_the_host_the_model_and_what_is_sent()
    {
        var presenter = new ScriptedPresenter((dialog, _) =>
        {
            dialog.Allow();
            return Task.CompletedTask;
        });

        AiConsentDecision decision = await Prompt(presenter).RequestAsync(Request, TestContext.Current.CancellationToken);

        Assert.Equal(AiConsentDecision.Allow, decision);
        AiConsentDialogViewModel shown = Assert.Single(presenter.Shown);
        Assert.Equal("要把內容送到「Example AI」嗎？", shown.Title);
        Assert.Equal("端點：ai.example.com", shown.EndpointText);
        Assert.Equal("模型：Example Model（example-model-1）", shown.ModelText);
        Assert.Equal("這次會送出：郵件的標頭（寄件者、收件者、日期、主旨、附件檔名）與內文、你輸入的指示、問題或描述", shown.ContentText);
        Assert.Equal("郵件內容會送到這個服務。這個服務如何使用與保存資料，依它的資料政策而定。", shown.WarningText);
        Assert.Contains("可以在 AI 設定的「資料外傳」撤回", shown.RememberText, StringComparison.Ordinal);
        Assert.Equal(("允許", "取消"), (shown.AllowText, shown.CancelText));
        Assert.All(
            new[] { shown.EndpointText, shown.ModelText, shown.ContentText, shown.WarningText, shown.RememberText },
            line => Assert.Contains(line, shown.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancel_returns_cancel()
    {
        var presenter = new ScriptedPresenter((dialog, _) =>
        {
            dialog.Cancel();
            return Task.CompletedTask;
        });

        Assert.Equal(AiConsentDecision.Cancel, await Prompt(presenter).RequestAsync(Request, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_dialog_closed_without_an_answer_counts_as_cancel()
    {
        var presenter = new ScriptedPresenter((_, _) => Task.CompletedTask);

        Assert.Equal(AiConsentDecision.Cancel, await Prompt(presenter).RequestAsync(Request, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_first_answer_is_the_decision()
    {
        var dialog = new AiConsentDialogViewModel(Request);

        dialog.Allow();
        dialog.Cancel();

        Assert.True(dialog.IsDecided);
        Assert.Equal(AiConsentDecision.Allow, dialog.Decision);
    }

    [Fact]
    public async Task Cancelling_the_task_closes_the_dialog_and_ends_with_cancellation()
    {
        using var cancellation = new CancellationTokenSource();
        CancellationToken seen = default;
        var presenter = new ScriptedPresenter(async (_, token) =>
        {
            seen = token;
            await Task.Delay(Timeout.Infinite, token);
        });

        Task<AiConsentDecision> request = Prompt(presenter).RequestAsync(Request, cancellation.Token);
        Assert.False(request.IsCompleted);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal(cancellation.Token, seen);
    }

    [Fact]
    public async Task An_already_cancelled_task_shows_nothing()
    {
        var presenter = new ScriptedPresenter((_, _) => Task.CompletedTask);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Prompt(presenter).RequestAsync(Request, new CancellationToken(canceled: true)));
        Assert.Empty(presenter.Shown);
    }

    [Fact]
    public async Task A_failure_to_show_the_dialog_is_returned_to_the_gateway()
    {
        var presenter = new ScriptedPresenter((_, _) => throw new InvalidOperationException("No window can show the AI consent dialog."));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Prompt(presenter).RequestAsync(Request, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_provider_that_confirms_each_send_says_it_will_ask_again_and_an_unnamed_model_shows_its_identifier()
    {
        var dialog = new AiConsentDialogViewModel(Request with { EachSend = true, ModelDisplayName = "example-model-1" });

        Assert.Equal("這個供應者設定了每次送出前確認，下一次仍會詢問。", dialog.RememberText);
        Assert.Equal("模型：example-model-1", dialog.ModelText);
    }

    [Fact]
    public async Task The_dialog_is_created_and_shown_on_the_interface_thread()
    {
        var ui = new QueuedSynchronizationContext();
        var presenter = new ScriptedPresenter((dialog, _) =>
        {
            dialog.Allow();
            return Task.CompletedTask;
        });

        Task<AiConsentDecision> request = new AiConsentPrompt(presenter, ui).RequestAsync(Request, TestContext.Current.CancellationToken);
        Assert.Empty(presenter.Shown);
        ui.RunAll();

        Assert.Equal(AiConsentDecision.Allow, await request);
    }

    private static AiConsentPrompt Prompt(IAiConsentPresenter presenter) => new(presenter, new InlineSynchronizationContext());

    private sealed class ScriptedPresenter(Func<AiConsentDialogViewModel, CancellationToken, Task> show) : IAiConsentPresenter
    {
        public List<AiConsentDialogViewModel> Shown { get; } = [];

        public Task ShowAsync(AiConsentDialogViewModel dialog, CancellationToken cancellationToken)
        {
            Shown.Add(dialog);
            return show(dialog, cancellationToken);
        }
    }
}
