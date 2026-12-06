using MailDesk.Core.Ai;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai;

/// <summary>「功能與預算」分頁：預設與大量模型、每個動作的模型與推理強度、預算與用量（費用未知）、功能開關與清除快取。</summary>
public sealed class AiFeaturesPageTests : IDisposable
{
    private readonly AiHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Without_a_default_model_the_page_explains_that_ai_is_not_set_up()
    {
        AiFeaturesPageViewModel page = await OpenAsync();

        Assert.Equal(["未選擇"], page.DefaultModelChoices.Select(choice => choice.Text));
        Assert.Equal("還沒有任何模型設定檔。先在「供應者與模型」新增供應者與模型。", page.DefaultModelNote);
    }

    [Fact]
    public async Task Choosing_the_default_and_bulk_models_saves_them_immediately()
    {
        AiProviderSettings provider = _harness.Settings.Seed(AiHarness.Remote());
        _harness.Settings.SeedModel(provider.Id, "model-quality");
        _harness.Settings.SeedModel(provider.Id, "model-bulk");
        AiFeaturesPageViewModel page = await OpenAsync();
        Assert.Equal(["未選擇", "model-quality（Example AI）", "model-bulk（Example AI）"], page.DefaultModelChoices.Select(choice => choice.Text));
        Assert.Equal("未選擇", page.DefaultModel.Text);
        Assert.Equal("沒有預設模型時 AI 視為尚未設定；選一個模型設定檔作為預設模型。", page.DefaultModelNote);

        page.DefaultModel = page.DefaultModelChoices[1];
        page.BulkModel = page.ModelChoices.Single(choice => choice.Text.StartsWith("model-bulk", StringComparison.Ordinal));

        Assert.Equal(["SetDefaultModel model-quality", "SetBulkModel model-bulk"], _harness.Settings.Calls);
        Assert.True(_harness.Settings.Current.IsConfigured);
        Assert.Null(page.DefaultModelNote);
        Assert.Equal("使用預設模型", page.ModelChoices[0].Text);
    }

    [Fact]
    public async Task Each_action_saves_its_model_and_effort_and_says_when_the_model_ignores_effort()
    {
        AiProviderSettings anthropic = _harness.Settings.Seed(AiHarness.Remote("Claude", "https://claude.example.com") with { Kind = AiProviderKind.Anthropic });
        AiProviderSettings local = _harness.Settings.Seed(AiHarness.Remote("Local", "http://127.0.0.1:11434/v1"));
        _harness.Settings.SeedModel(anthropic.Id, "quality-model", makeDefault: true);
        _harness.Settings.SeedModel(local.Id, "local-model");
        AiFeaturesPageViewModel page = await OpenAsync();
        Assert.Equal(AiActions.All, page.Actions.Select(row => row.Action));

        AiActionRowViewModel summarize = page.Actions.Single(row => row.Action == AiAction.Summarize);
        Assert.Equal("摘要", summarize.Name);
        Assert.Equal("使用預設模型", summarize.Model.Text);
        Assert.Equal("低", summarize.Effort.Text);
        Assert.Null(summarize.EffortNote);
        Assert.Equal("中", page.Actions.Single(row => row.Action == AiAction.SuggestReplies).Effort.Text);

        summarize.Effort = page.EffortChoices.Single(choice => choice.Value == AiEffort.High);
        summarize.Model = page.ModelChoices.Single(choice => choice.Text.StartsWith("local-model", StringComparison.Ordinal));

        Assert.Equal(["SetAction Summarize default High", "SetAction Summarize local-model High"], _harness.Settings.Calls);
        Assert.Equal("這個模型不使用推理強度。", summarize.EffortNote);
        Assert.Equal(AiEffort.High, _harness.Settings.Current.EffortFor(AiAction.Summarize));
    }

    [Fact]
    public async Task Budget_limits_are_validated_and_saved_with_an_empty_field_meaning_no_limit()
    {
        AiFeaturesPageViewModel page = await OpenAsync();
        Assert.False(page.IsBudgetDirty);

        page.DailyCostText = "abc";
        Assert.Equal("請輸入不小於 0 的金額，或留空。", page.DailyCostError);
        page.MonthlyTokenText = "-5";
        Assert.Equal("請輸入不小於 0 的整數，或留空。", page.MonthlyTokenError);
        Assert.False(page.SaveBudgetCommand.CanExecute(null));

        page.DailyCostText = "1.5";
        page.MonthlyTokenText = "200,000";
        Assert.True(page.SaveBudgetCommand.CanExecute(null));
        page.SaveBudgetCommand.Execute(null);

        Assert.Equal(new AiBudgetSettings { DailyCostLimit = 1.5m, MonthlyTokenLimit = 200_000 }, _harness.Settings.Current.Budget);
        Assert.Equal("預算已儲存。", page.BudgetMessage);
        Assert.False(page.IsBudgetDirty);

        page.DailyCostText = string.Empty;
        page.SaveBudgetCommand.Execute(null);

        Assert.Equal(new AiBudgetSettings { MonthlyTokenLimit = 200_000 }, _harness.Settings.Current.Budget);
    }

    [Fact]
    public async Task Unsaved_budget_changes_are_asked_about_before_the_window_closes()
    {
        AiFeaturesPageViewModel page = await OpenAsync();
        page.DailyCostText = "2";

        Task<bool> leaving = page.ConfirmLeaveAsync();
        Assert.Equal("預算有尚未儲存的變更。", _harness.Dialogs.Shown[^1].Dialog.Message);
        _harness.Answer(ConfirmationChoice.Primary);

        Assert.True(await leaving);
        Assert.Equal(2m, _harness.Settings.Current.Budget.DailyCostLimit);
    }

    [Fact]
    public async Task Usage_shows_unknown_cost_instead_of_zero_and_names_the_limits()
    {
        _harness.Gateway.Usage = new AiUsageOverview(
            new AiUsagePeriod(FixedTimeProvider.Thursday, 2, 1_500, 0m, 2),
            new AiUsagePeriod(FixedTimeProvider.Thursday, 5, 9_000, 0.5m, 2),
            new AiBudgetSettings { DailyCostLimit = 1m, MonthlyTokenLimit = 100_000 });

        AiFeaturesPageViewModel page = await OpenAsync();

        Assert.Equal("今天：2 次呼叫、1,500 token、費用 未知。上限：US$1.00。", page.TodayText);
        Assert.Equal("本月：5 次呼叫、9,000 token、費用 至少 US$0.50（2 次呼叫的費用未知）。上限：100,000 token。", page.MonthText);
        Assert.StartsWith("部分呼叫的費用未知", page.UsageNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_any_calls_the_cost_is_a_known_zero_and_there_is_no_limit()
    {
        AiFeaturesPageViewModel page = await OpenAsync();

        Assert.Equal("今天：0 次呼叫、0 token、費用 US$0.00。沒有上限。", page.TodayText);
        Assert.Null(page.UsageNote);
        Assert.Contains("GetUsage", _harness.Gateway.Calls);
    }

    [Fact]
    public async Task Clearing_the_cache_asks_first_and_reports_how_many_results_were_removed()
    {
        AiFeaturesPageViewModel page = await OpenAsync();

        Task cancelled = page.ClearCacheAsync();
        Assert.Equal("清除全部的 AI 快取？", _harness.Dialogs.Shown[^1].Dialog.Title);
        Assert.Equal(ConfirmationChoice.Cancel, _harness.Dialogs.Shown[^1].Dialog.DefaultChoice);
        _harness.Answer(ConfirmationChoice.Cancel);
        await cancelled;
        Assert.DoesNotContain("ClearCache", _harness.Gateway.Calls);
        Assert.Null(page.CacheResultText);

        Task clearing = page.ClearCacheAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        await clearing;

        Assert.Contains("ClearCache", _harness.Gateway.Calls);
        Assert.Equal("已清除 3 筆 AI 結果。", page.CacheResultText);
    }

    [Fact]
    public async Task A_failed_cache_clear_is_reported()
    {
        _harness.Gateway.ClearFailure = new IOException("The database is locked.");
        AiFeaturesPageViewModel page = await OpenAsync();

        Task clearing = page.ClearCacheAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        await clearing;

        Assert.Equal("無法清除 AI 快取。", page.CacheResultText);
        Assert.IsType<IOException>(Assert.Single(_harness.Failures));
    }

    [Fact]
    public async Task Feature_switches_and_suppressed_languages_are_saved_immediately()
    {
        _harness.Settings.Replace(settings => settings with { Features = new AiFeatureSettings { SuppressedTranslationLanguages = ["en", "ja"] } });
        _harness.Settings.Calls.Clear();
        AiFeaturesPageViewModel page = await OpenAsync();
        Assert.True(page.ReadingCard);
        Assert.True(page.TranslationPrompt);
        Assert.Equal(["English（en）", "日本語（ja）"], page.SuppressedLanguages.Select(language => language.Text));

        page.ReadingCard = false;
        page.TranslationPrompt = false;
        page.SuppressedLanguages[0].RemoveCommand.Execute(null);

        AiFeatureSettings features = _harness.Settings.Current.Features;
        Assert.False(features.ReadingCard);
        Assert.False(features.TranslationPrompt);
        Assert.Equal(["ja"], features.SuppressedTranslationLanguages);
        Assert.Equal(["日本語（ja）"], page.SuppressedLanguages.Select(language => language.Text));
        Assert.Equal(["SetFeatures", "SetFeatures", "SetFeatures"], _harness.Settings.Calls);
    }

    private async Task<AiFeaturesPageViewModel> OpenAsync()
    {
        var page = new AiFeaturesPageViewModel(_harness.Services, _harness.Context);
        await page.LoadAsync();
        return page;
    }
}
