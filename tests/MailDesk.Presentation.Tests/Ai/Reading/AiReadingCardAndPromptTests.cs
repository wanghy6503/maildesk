using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Ai.Reading;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai.Reading;

/// <summary>
/// 閱讀區的精簡卡片（只在有快取的摘要時出現、不執行任何 AI、可以在設定中關閉）與翻譯的提示
/// （語言與介面語言不同、自己寄出的不提示、不再提示的語言、按下才翻譯）。
/// </summary>
public sealed class AiReadingCardAndPromptTests : IDisposable
{
    private const string English = "Hi team, please review the attached proposal and send me your comments before Friday. Thank you for your help with this project.";

    private readonly ReadingAssistantHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task The_card_appears_only_when_a_cached_summary_exists_and_never_runs_ai()
    {
        using var card = new AiReadingCardViewModel(_harness.Services, _harness.Source, _harness.Panel);
        _harness.Assistant.CachedSummaries[ReadingData.First] = Cached("第一點", "第二點", "第三點");

        _harness.Source.Show(ReadingData.Second);
        await card.CurrentRefresh;

        Assert.False(card.IsVisible);
        Assert.Empty(card.Points);

        _harness.Source.Show(ReadingData.First);
        await card.CurrentRefresh;

        Assert.True(card.IsVisible);
        Assert.Equal(["第一點", "第二點"], card.Points);
        Assert.Equal("AI 摘要（先前的結果）", card.Title);
        Assert.All(_harness.Assistant.Calls, call => Assert.StartsWith("findCachedSummary", call, StringComparison.Ordinal));
        Assert.Empty(_harness.Assistant.Prepared);
        Assert.Empty(_harness.Assistant.Runs);
    }

    [Fact]
    public async Task The_card_is_hidden_when_turned_off_in_settings_or_when_ai_is_not_configured()
    {
        using var card = new AiReadingCardViewModel(_harness.Services, _harness.Source, _harness.Panel);
        _harness.Assistant.CachedSummaries[ReadingData.First] = Cached("重點");
        _harness.Source.Show(ReadingData.First);
        await card.CurrentRefresh;
        Assert.True(card.IsVisible);

        _harness.Settings.SetFeatures(_harness.Settings.Current.Features with { ReadingCard = false });
        await card.CurrentRefresh;
        Assert.False(card.IsVisible);

        _harness.Settings.SetFeatures(_harness.Settings.Current.Features with { ReadingCard = true });
        await card.CurrentRefresh;
        Assert.True(card.IsVisible);

        int lookups = _harness.Assistant.Calls.Count;
        _harness.Availability.IsConfigured = false;
        await card.CurrentRefresh;

        Assert.False(card.IsVisible);
        Assert.Equal(lookups, _harness.Assistant.Calls.Count);
    }

    [Fact]
    public async Task A_summary_finished_in_the_panel_shows_the_card_as_this_result_until_another_thread_is_shown_and_open_assistant_opens_the_panel()
    {
        using var card = new AiReadingCardViewModel(_harness.Services, _harness.Source, _harness.Panel);
        _harness.Source.Show(ReadingData.First);
        await card.CurrentRefresh;
        Assert.False(card.IsVisible);

        await _harness.Panel.RunCommand.ExecuteAsync(null);
        _harness.Assistant.CachedSummaries[ReadingData.First] = Cached("剛完成的重點");
        _harness.Assistant.LastRun.FakeTask.Publish(ReadingData.Snapshot(AiTaskState.Completed));
        await card.CurrentRefresh;

        Assert.True(card.IsVisible);
        Assert.Equal(["剛完成的重點"], card.Points);
        Assert.Equal("AI 摘要", card.Title);

        _harness.Source.Show(ReadingData.Second);
        await card.CurrentRefresh;
        _harness.Source.Show(ReadingData.First);
        await card.CurrentRefresh;
        Assert.Equal("AI 摘要（先前的結果）", card.Title);

        card.OpenCommand.Execute(null);
        Assert.True(_harness.Panel.IsOpen);
    }

    [Theory]
    [InlineData(DetectedLanguage.English, false, true, true, true)]
    [InlineData(DetectedLanguage.Japanese, false, true, true, true)]
    [InlineData(DetectedLanguage.TraditionalChinese, false, true, true, false)]
    [InlineData(DetectedLanguage.SimplifiedChinese, false, true, true, false)]
    [InlineData(DetectedLanguage.English, true, true, true, false)]
    [InlineData(DetectedLanguage.English, false, false, true, false)]
    [InlineData(DetectedLanguage.English, false, true, false, false)]
    public void The_prompt_rule_checks_language_sender_configuration_and_the_setting(DetectedLanguage language, bool sentByMe, bool configured, bool enabled, bool expected)
    {
        var features = new AiFeatureSettings { TranslationPrompt = enabled };

        Assert.Equal(expected, AiTranslationPromptViewModel.ShouldPrompt(language, sentByMe, configured, features, AiOutputLanguage.TraditionalChinese));
    }

    [Fact]
    public void The_prompt_rule_skips_suppressed_languages_and_text_too_short_to_detect_and_follows_an_english_interface()
    {
        var suppressed = new AiFeatureSettings { SuppressedTranslationLanguages = ["EN"] };

        Assert.False(AiTranslationPromptViewModel.ShouldPrompt(DetectedLanguage.English, false, true, suppressed, AiOutputLanguage.TraditionalChinese));
        Assert.False(AiTranslationPromptViewModel.ShouldPrompt(null, false, true, AiFeatureSettings.Default, AiOutputLanguage.TraditionalChinese));
        Assert.False(AiTranslationPromptViewModel.ShouldPrompt(DetectedLanguage.English, false, true, AiFeatureSettings.Default, AiOutputLanguage.English));
        Assert.True(AiTranslationPromptViewModel.ShouldPrompt(DetectedLanguage.TraditionalChinese, false, true, AiFeatureSettings.Default, AiOutputLanguage.English));
    }

    [Fact]
    public async Task The_prompt_is_about_the_latest_message_not_sent_by_me_and_translates_only_when_pressed()
    {
        _harness.Threads.Threads[ReadingData.First] = ReadingData.Thread(
            ReadingData.First,
            ReadingData.Message(101, "partner@example.org", English),
            ReadingData.Message(102, "me@example.com", "我會在週五前回覆你，謝謝你的耐心等待，我們這邊也在確認相關的細節與時程，請再稍候。"),
            ReadingData.Message(103, "me@example.com", English, draft: true));
        AiTranslationPromptViewModel prompt = _harness.Panel.TranslationPrompt;

        _harness.Source.Show(ReadingData.First);
        await prompt.CurrentRefresh;

        Assert.True(prompt.IsVisible);
        Assert.Equal("這封郵件看起來是英文，要翻譯嗎？", prompt.Text);
        Assert.Equal(new MessageId(101), prompt.Message);
        Assert.Empty(_harness.Assistant.Calls);

        prompt.TranslateCommand.Execute(null);
        await _harness.Panel.CurrentRun;

        Assert.True(_harness.Panel.IsOpen);
        (AiAction action, AiReadingScope scope, AiReadingOptions options, _, _) = Assert.Single(_harness.Assistant.Prepared);
        Assert.Equal(AiAction.Translate, action);
        Assert.Equal(AiReadingScope.ForMessage(ReadingData.First, new MessageId(101)), scope);
        Assert.Equal("zh-TW", options.Language.Tag);
    }

    [Fact]
    public async Task Mail_sent_by_me_is_never_prompted()
    {
        _harness.Threads.Threads[ReadingData.First] = ReadingData.Thread(ReadingData.First, ReadingData.Message(101, "me@example.com", English));
        AiTranslationPromptViewModel prompt = _harness.Panel.TranslationPrompt;

        _harness.Source.Show(ReadingData.First);
        await prompt.CurrentRefresh;

        Assert.False(prompt.IsVisible);
        Assert.Null(prompt.Text);
    }

    [Fact]
    public async Task Suppressing_a_language_saves_it_and_hides_the_prompt_on_the_card_too()
    {
        _harness.Threads.Threads[ReadingData.First] = ReadingData.Thread(ReadingData.First, ReadingData.Message(101, "partner@example.org", English));
        using var card = new AiReadingCardViewModel(_harness.Services, _harness.Source, _harness.Panel);
        AiTranslationPromptViewModel prompt = card.TranslationPrompt;
        _harness.Source.Show(ReadingData.First);
        await prompt.CurrentRefresh;
        Assert.True(card.HasContent);

        prompt.SuppressCommand.Execute(null);
        await prompt.CurrentRefresh;

        Assert.Equal(["en"], _harness.Settings.Current.Features.SuppressedTranslationLanguages);
        Assert.False(prompt.IsVisible);
        Assert.False(card.HasContent);
    }

    [Fact]
    public async Task Turning_off_the_prompt_in_settings_hides_it()
    {
        _harness.Threads.Threads[ReadingData.First] = ReadingData.Thread(ReadingData.First, ReadingData.Message(101, "partner@example.org", English));
        AiTranslationPromptViewModel prompt = _harness.Panel.TranslationPrompt;
        _harness.Source.Show(ReadingData.First);
        await prompt.CurrentRefresh;
        Assert.True(prompt.IsVisible);

        _harness.Settings.SetFeatures(_harness.Settings.Current.Features with { TranslationPrompt = false });
        await prompt.CurrentRefresh;

        Assert.False(prompt.IsVisible);
    }

    private static AiCachedSummary Cached(params string[] points) => new(
        new AiSummaryResult([.. points.Select(point => new AiSourcedText(point, [], AiItemMarks.None))], [], AiNeedsAction.No, string.Empty),
        new AiCachedResult("{}", FixedTimeProvider.Thursday, new AiModelProfileId("model"), 1, "Llama 3", null, AiUsageTotals.Zero));
}
