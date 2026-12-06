using MailDesk.Core.Conversion;
using MailDesk.Presentation.Conversion;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Conversion;

/// <summary>
/// 第一次的選擇：有帳號之後以通知列詢問一次；兩個動作（建議的在前）與關閉各自的結果；回應之後不再詢問；
/// 回應之前在設定中做了選擇時收回通知、不改變那個選擇。
/// </summary>
public sealed class ConversionFirstChoicePromptTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeDisplaySettings _display = new();
    private readonly FakeDirectory _directory = new();
    private readonly RecordingAnnouncer _announcer = new();
    private readonly NotificationBarService _notifications;
    private readonly List<Exception> _failures = [];
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    public ConversionFirstChoicePromptTests() => _notifications = new NotificationBarService(_announcer);

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task With_an_account_and_no_answer_yet_the_question_is_asked_with_the_recommended_choice_first()
    {
        using ConversionFirstChoicePrompt prompt = Create();

        await prompt.StartAsync(_cancellationToken);

        Notification notification = Assert.Single(_notifications.Items);
        Assert.Equal(ConversionFirstChoicePrompt.NotificationId, notification.Id);
        Assert.Equal("要把簡體中文顯示為台灣繁體嗎？", notification.Title);
        Assert.Contains("關閉這則通知表示不轉換", notification.Message, StringComparison.Ordinal);
        Assert.Equal(["台灣字形與常用詞彙（建議）", "只轉換字形"], notification.Actions.Select(action => action.Label));
        Assert.True(notification.IsDismissible);
        Assert.True(prompt.IsAsking);
        Assert.Single(_announcer.Announcements);
        Assert.Empty(_display.Writes);
    }

    [Fact]
    public async Task A_new_profile_is_asked_after_the_first_account_is_added()
    {
        _directory.Value = Mail.Directory();
        using ConversionFirstChoicePrompt prompt = Create();

        await prompt.StartAsync(_cancellationToken);
        Assert.Empty(_notifications.Items);

        _directory.Change(Mail.Directory(Mail.WorkAccount));

        Assert.Equal(ConversionFirstChoicePrompt.NotificationId, Assert.Single(_notifications.Items).Id);
    }

    [Fact]
    public async Task An_answered_question_is_never_asked_again()
    {
        _display.Load(DisplayConversionSettings.Default with { FirstChoiceAsked = true });
        using ConversionFirstChoicePrompt prompt = Create();

        await prompt.StartAsync(_cancellationToken);
        _directory.Change(Mail.Directory(Mail.WorkAccount, Mail.PersonalAccount));

        Assert.Empty(_notifications.Items);
        Assert.False(prompt.IsAsking);
    }

    [Fact]
    public async Task The_recommended_action_turns_on_characters_and_phrases_and_records_the_answer()
    {
        using ConversionFirstChoicePrompt prompt = Create();
        await prompt.StartAsync(_cancellationToken);

        await _notifications.InvokeActionAsync(ConversionFirstChoicePrompt.NotificationId, 0);

        Assert.Equal(ChineseConversionMode.TaiwanPhrases, _display.Current.GlobalMode);
        Assert.True(_display.Current.FirstChoiceAsked);
        Assert.Equal([DisplayConversionChanges.GlobalMode, DisplayConversionChanges.FirstChoice], _display.Writes);
        Assert.Empty(_notifications.Items);
        Assert.False(prompt.IsAsking);
    }

    [Fact]
    public async Task The_second_action_turns_on_characters_only()
    {
        using ConversionFirstChoicePrompt prompt = Create();
        await prompt.StartAsync(_cancellationToken);

        await _notifications.InvokeActionAsync(ConversionFirstChoicePrompt.NotificationId, 1);

        Assert.Equal(ChineseConversionMode.TaiwanCharacters, _display.Current.GlobalMode);
        Assert.True(_display.Current.FirstChoiceAsked);
        Assert.Empty(_notifications.Items);
    }

    [Fact]
    public async Task Closing_the_notification_means_do_not_convert_and_records_the_answer()
    {
        using ConversionFirstChoicePrompt prompt = Create();
        await prompt.StartAsync(_cancellationToken);

        Assert.True(_notifications.Dismiss(ConversionFirstChoicePrompt.NotificationId));

        Assert.Equal(ChineseConversionMode.Off, _display.Current.GlobalMode);
        Assert.True(_display.Current.FirstChoiceAsked);
        Assert.Equal([DisplayConversionChanges.FirstChoice], _display.Writes);
        Assert.False(prompt.IsAsking);
    }

    [Fact]
    public async Task After_the_answer_more_accounts_do_not_bring_the_question_back()
    {
        using ConversionFirstChoicePrompt prompt = Create();
        await prompt.StartAsync(_cancellationToken);
        await _notifications.InvokeActionAsync(ConversionFirstChoicePrompt.NotificationId, 0);

        _directory.Change(Mail.Directory(Mail.WorkAccount, Mail.PersonalAccount));

        Assert.Empty(_notifications.Items);
        Assert.Single(_announcer.Announcements);
    }

    [Fact]
    public async Task Choosing_a_mode_in_settings_while_asked_withdraws_the_question_and_keeps_that_choice()
    {
        using ConversionFirstChoicePrompt prompt = Create();
        await prompt.StartAsync(_cancellationToken);

        _display.SetGlobalMode(ChineseConversionMode.TaiwanCharacters);

        Assert.Empty(_notifications.Items);
        Assert.Equal(ChineseConversionMode.TaiwanCharacters, _display.Current.GlobalMode);
        Assert.True(_display.Current.FirstChoiceAsked);
        Assert.False(prompt.IsAsking);
    }

    [Fact]
    public async Task Choosing_a_mode_in_settings_before_any_account_exists_counts_as_the_answer()
    {
        _directory.Value = Mail.Directory();
        using ConversionFirstChoicePrompt prompt = Create();
        await prompt.StartAsync(_cancellationToken);

        _display.SetGlobalMode(ChineseConversionMode.TaiwanPhrases);
        _directory.Change(Mail.Directory(Mail.WorkAccount));

        Assert.Empty(_notifications.Items);
        Assert.True(_display.Current.FirstChoiceAsked);
    }

    [Fact]
    public async Task Leaving_without_an_answer_asks_again_on_the_next_start()
    {
        using (ConversionFirstChoicePrompt first = Create())
        {
            await first.StartAsync(_cancellationToken);
        }

        Assert.False(_display.Current.FirstChoiceAsked);
        var nextRun = new NotificationBarService(new RecordingAnnouncer());
        using ConversionFirstChoicePrompt second = new(_display, _directory, nextRun, new InlineSynchronizationContext(), _failures.Add);

        await second.StartAsync(_cancellationToken);

        Assert.Equal(ConversionFirstChoicePrompt.NotificationId, Assert.Single(nextRun.Items).Id);
    }

    [Fact]
    public async Task A_failure_saving_the_answer_is_reported_and_the_question_is_not_asked_again_in_this_run()
    {
        using ConversionFirstChoicePrompt prompt = Create();
        await prompt.StartAsync(_cancellationToken);
        var failure = new IOException("disk full");
        _display.WriteFailure = failure;

        await _notifications.InvokeActionAsync(ConversionFirstChoicePrompt.NotificationId, 0);

        Assert.Same(failure, Assert.Single(_failures));
        Assert.Empty(_notifications.Items);
        Assert.False(prompt.IsAsking);
    }

    private ConversionFirstChoicePrompt Create() => new(_display, _directory, _notifications, new InlineSynchronizationContext(), _failures.Add);
}
