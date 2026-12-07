using MailDesk.Core.Ai;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Settings.Pages;
using MailDesk.Presentation.Tests.Ai;
using MailDesk.Presentation.Tests.Ai.Proposals;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Rules;

namespace MailDesk.Presentation.Tests.Settings.Pages;

/// <summary>
/// 稍後處理、規則、AI 與關於：設定經由擁有者保存；規則與 AI 只顯示摘要並以連結開啟各自的管理視窗；
/// 以範例資料啟動時不能使用的項目顯示為停用並說明。
/// </summary>
public sealed class SummaryPagesTests
{
    private static readonly SettingsCenterPageContext Context = new(() => null, (_, _) => { }, CancellationToken.None);

    [Fact]
    public void Wake_on_reply_is_saved_through_the_snooze_service_and_is_unavailable_with_sample_data()
    {
        var snooze = new FakeSnoozeService();
        using var page = new SnoozePage(snooze);
        Assert.True(page.Available);
        Assert.True(page.WakeOnReply);

        page.WakeOnReply = false;
        Assert.Equal(["setWakesOnReply"], snooze.Calls);

        using var sample = new SnoozePage(null);
        Assert.False(sample.Available);
        Assert.Equal(SettingsPage.SampleDataUnavailableText, sample.Note);
        sample.WakeOnReply = true;
        Assert.False(sample.WakeOnReply);
    }

    [Fact]
    public async Task The_rules_page_counts_rules_per_account_lists_the_turned_off_ones_and_opens_the_rules_window()
    {
        var rules = new FakeRules();
        rules.Add(Mail.Work, "Newsletters");
        rules.Add(Mail.Work, "Old filter", FakeRules.Definition("Old filter", enabled: false));
        var launcher = new RecordingRulesLauncher();
        using var page = new RulesPage(rules, new FakeDirectory(), launcher, null, Context);

        await page.LoadAsync();

        Assert.Equal(2, page.Accounts.Count);
        AccountRulesSummary work = page.Accounts.Single(account => account.AccountName == Mail.WorkAccount.Name);
        Assert.Equal(SettingsStrings.Format("Rules.Count", 2, 1), work.Summary);
        Assert.Contains("Old filter", work.DisabledRules, StringComparison.Ordinal);
        Assert.Null(page.Accounts.Single(account => account.AccountName == Mail.PersonalAccount.Name).DisabledRules);

        work.Open.Execute(null);
        page.OpenRulesCommand.Execute(null);
        Assert.Equal([Mail.Work, (AccountId?)null], launcher.Opened);
    }

    [Fact]
    public async Task The_rules_page_reads_again_when_the_rules_change()
    {
        var rules = new FakeRules();
        using var page = new RulesPage(rules, new FakeDirectory(), new RecordingRulesLauncher(), null, Context);
        await page.LoadAsync();
        Assert.All(page.Accounts, account => Assert.Equal(SettingsStrings.Format("Rules.Count", 0, 0), account.Summary));

        rules.Add(Mail.Work, "New rule");
        await rules.UpdateAsync(rules.Of(Mail.Work)[0].Id, FakeRules.Definition("New rule"), TestContext.Current.CancellationToken);
        await Task.Yield();

        Assert.Equal(SettingsStrings.Format("Rules.Count", 1, 0), page.Accounts.Single(account => account.AccountName == Mail.WorkAccount.Name).Summary);
    }

    [Fact]
    public async Task With_sample_data_the_rules_page_is_unavailable_and_says_so()
    {
        using var page = new RulesPage(null, new FakeDirectory(), null, null, Context);
        await page.LoadAsync();

        Assert.False(page.Available);
        Assert.Equal(SettingsPage.SampleDataUnavailableText, page.Note);
        Assert.Empty(page.Accounts);
        Assert.False(page.OpenRulesCommand.CanExecute(null));
    }

    [Fact]
    public void The_ai_page_summarises_the_setup_and_links_to_every_page_of_the_ai_window()
    {
        var settings = new FakeAiSettingsService();
        var launcher = new RecordingAiLauncher();
        using var page = new AiPage(settings, null, launcher, null, Context);

        Assert.True(page.Available);
        Assert.Equal(SettingsStrings.Get("Ai.Status.NotConfigured"), page.StatusText);
        Assert.Equal(
            [
                AiSettingsPageIds.Providers,
                AiSettingsPageIds.Features,
                AiSettingsPageIds.CustomActions,
                AiSettingsPageIds.SmartTriage,
                AiSettingsPageIds.DataSharing,
                AiSettingsPageIds.MailboxAccess,
                AiSettingsPageIds.Mcp,
                AiSettingsPageIds.Audit,
            ],
            page.Links.Select(link => link.PageId));
        Assert.All(page.Links, link => Assert.False(string.IsNullOrWhiteSpace(link.Title)));

        page.Links.Single(link => link.PageId == AiSettingsPageIds.Mcp).Open.Execute(null);
        Assert.Equal([AiSettingsPageIds.Mcp], launcher.Opened);
    }

    [Fact]
    public void The_ai_status_follows_changes_to_the_ai_settings()
    {
        var settings = new FakeAiSettingsService();
        using var page = new AiPage(settings, null, new RecordingAiLauncher(), null, Context);
        List<string?> changes = [];
        page.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        AiProviderSettings provider = settings.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", null);
        AiModelProfile model = settings.AddModel(new AiModelProfileDraft(provider.Id, "local-model", "Local model", 8_192, 2_048, AiModelCapabilities.Streaming));
        settings.SetDefaultModel(model.Id);

        Assert.Contains(nameof(AiPage.StatusText), changes);
        Assert.Equal(SettingsStrings.Format("Ai.Status.Configured", model.DisplayName), page.StatusText);
    }

    [Fact]
    public void With_sample_data_the_ai_page_is_unavailable_and_has_no_links()
    {
        using var page = new AiPage(null, null, null, null, Context);

        Assert.False(page.Available);
        Assert.Equal(SettingsPage.SampleDataUnavailableText, page.Note);
        Assert.Empty(page.Links);
        Assert.Equal(SettingsStrings.Get("Ai.Status.Unavailable"), page.StatusText);
    }

    [Fact]
    public void The_about_page_shows_the_version_and_profile_and_opens_the_files_that_exist()
    {
        List<string> opened = [];
        var info = new AboutInfo("1.2.3", @"C:\Profiles\MailDesk", @"C:\App\LICENSE", @"C:\App\THIRD_PARTY_NOTICES.md", path => path.EndsWith("LICENSE", StringComparison.Ordinal), path =>
        {
            opened.Add(path);
            return true;
        });
        using var page = new AboutPage(info);

        Assert.Equal("1.2.3", page.Version);
        Assert.Equal(@"C:\Profiles\MailDesk", page.ProfileDirectory);

        page.OpenLicenseCommand.Execute(null);
        page.OpenProfileCommand.Execute(null);
        Assert.Equal([@"C:\App\LICENSE", @"C:\Profiles\MailDesk"], opened);
        Assert.Null(page.Message);

        page.OpenThirdPartyCommand.Execute(null);
        Assert.Equal(SettingsStrings.Get("About.FileMissing"), page.Message);
        Assert.Equal(2, opened.Count);
    }

    [Fact]
    public void The_about_page_explains_when_a_folder_cannot_be_opened()
    {
        using var page = new AboutPage(new AboutInfo("1.0", "profile", "license", "notices", _ => true, _ => false));

        page.OpenProfileCommand.Execute(null);

        Assert.Equal(SettingsStrings.Get("About.OpenFailed"), page.Message);
    }

    private sealed class RecordingRulesLauncher : IRulesLauncher
    {
        public List<AccountId?> Opened { get; } = [];

        public void Open(AccountId? account = null, RuleId? rule = null) => Opened.Add(account);
    }

    private sealed class RecordingAiLauncher : IAiSettingsLauncher
    {
        public List<string?> Opened { get; } = [];

        public void Open(string? page = null) => Opened.Add(page);
    }
}
