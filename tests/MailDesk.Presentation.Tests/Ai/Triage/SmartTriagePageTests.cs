using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Triage;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Triage;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai.Triage;

/// <summary>
/// 「智慧整理」分頁：預設關閉、啟用前說明送出的內容與端點（遠端時提醒並建議本機模型）、遠端的同意在同一個確認中取得、
/// 不能在背景執行的情形、每日上限的驗證與保存、今天的狀態；分頁不執行任何 AI。
/// </summary>
public sealed class SmartTriagePageTests : IDisposable
{
    private readonly AiHarness _harness = new();
    private readonly FakeTriageSettings _triage = new();
    private readonly FakeTriageResults _results = new();
    private readonly FakeDirectory _directory = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Every_account_starts_turned_off_with_the_default_limit_of_two_hundred_emails()
    {
        SmartTriagePageViewModel page = await OpenAsync();

        Assert.Equal(AiSettingsPageIds.SmartTriage, page.Id);
        Assert.Equal("智慧整理", page.Title);
        Assert.Equal(["青嶼科技（me@example.com）", "個人信箱（me@example.org）"], page.Accounts.Select(row => row.Name));
        Assert.All(page.Accounts, row => Assert.False(row.Enabled));
        Assert.All(page.Accounts, row => Assert.Equal("200", row.LimitText));
        Assert.All(page.Accounts, row => Assert.Equal(string.Empty, row.CostText));
        Assert.Equal("尚未設定 AI。先在「供應者與模型」新增模型，才能啟用智慧整理。", page.EndpointText);
        Assert.False(page.CanEnable);
    }

    [Fact]
    public async Task A_remote_endpoint_is_called_out_and_a_local_model_is_recommended()
    {
        AiProviderSettings provider = _harness.Settings.Seed(AiHarness.Remote(key: null));
        _harness.Settings.SeedModel(provider.Id, "remote-model", makeDefault: true);

        SmartTriagePageViewModel page = await OpenAsync();

        Assert.Equal("模型：remote-model；端點：ai.example.com（遠端）", page.EndpointText);
        Assert.True(page.IsRemote);
        Assert.Contains("ai.example.com", page.EndpointNote, StringComparison.Ordinal);
        Assert.Contains("建議改用本機模型", page.EndpointNote, StringComparison.Ordinal);
        Assert.Equal("送出的內容：郵件的標頭（寄件者、收件者、日期、主旨、附件檔名）與內文", page.ContentText);
    }

    [Fact]
    public async Task Turning_on_a_remote_endpoint_confirms_what_is_sent_where_and_records_the_consent()
    {
        AiProviderSettings provider = _harness.Settings.Seed(AiHarness.Remote(key: null));
        _harness.Settings.SeedModel(provider.Id, "remote-model", makeDefault: true);
        SmartTriagePageViewModel page = await OpenAsync();
        SmartTriageAccountRowViewModel row = page.Accounts[0];

        row.Enabled = true;

        ConfirmationDialog asked = Assert.Single(_harness.Dialogs.Shown).Dialog;
        Assert.Equal("啟用智慧整理？", asked.Title);
        Assert.Contains("遠端的 ai.example.com", asked.Message, StringComparison.Ordinal);
        Assert.Contains("郵件內容會送到這個服務", asked.Message, StringComparison.Ordinal);
        Assert.Empty(_triage.Saved);
        _harness.Answer(ConfirmationChoice.Primary);
        await page.CurrentWork;

        Assert.Equal(["GrantConsent"], _harness.Settings.Calls);
        Assert.True(Assert.Single(_triage.Saved).Enabled);
        Assert.True(_triage.ForAccount(Mail.Work).Enabled);
        Assert.True(row.Enabled);
        Assert.DoesNotContain(_harness.Gateway.Calls, call => call is "StartTask" or "OpenSession");
    }

    [Fact]
    public async Task Cancelling_the_confirmation_leaves_the_account_off()
    {
        AiProviderSettings provider = _harness.Settings.Seed(AiHarness.Remote(key: null));
        _harness.Settings.SeedModel(provider.Id, "remote-model", makeDefault: true);
        SmartTriagePageViewModel page = await OpenAsync();
        SmartTriageAccountRowViewModel row = page.Accounts[0];

        row.Enabled = true;
        _harness.Answer(ConfirmationChoice.Cancel);
        await page.CurrentWork;

        Assert.False(row.Enabled);
        Assert.Empty(_triage.Saved);
        Assert.Empty(_harness.Settings.Calls);
    }

    [Fact]
    public async Task A_local_endpoint_needs_no_consent_and_says_that_mail_stays_on_this_computer()
    {
        AiProviderSettings local = _harness.Settings.Seed(AiHarness.Remote("Ollama", "http://127.0.0.1:11434/v1"));
        _harness.Settings.SeedModel(local.Id, "local-model", makeDefault: true);
        SmartTriagePageViewModel page = await OpenAsync();

        page.Accounts[1].Enabled = true;
        Assert.Contains("不會離開這台電腦", _harness.Dialogs.Shown[^1].Dialog.Message, StringComparison.Ordinal);
        _harness.Answer(ConfirmationChoice.Primary);
        await page.CurrentWork;

        Assert.Empty(_harness.Settings.Calls);
        Assert.Equal(new SmartTriageAccountSettings(Mail.Personal, true), Assert.Single(_triage.Saved));
        Assert.False(page.IsRemote);
        Assert.Equal("這是本機的端點：郵件不會離開這台電腦。", page.EndpointNote);
    }

    [Fact]
    public async Task A_provider_that_confirms_each_send_cannot_be_used_in_the_background()
    {
        AiProviderSettings provider = _harness.Settings.Seed(AiHarness.Remote(key: null) with { ConfirmEachSend = true });
        _harness.Settings.SeedModel(provider.Id, "remote-model", makeDefault: true);
        SmartTriagePageViewModel page = await OpenAsync();

        page.Accounts[0].Enabled = true;
        await page.CurrentWork;

        Assert.False(page.CanEnable);
        Assert.Empty(_harness.Dialogs.Shown);
        Assert.False(page.Accounts[0].Enabled);
        Assert.Equal("這個供應者設了「每次送出前確認」，背景的智慧整理無法使用它。", page.Accounts[0].Message);
        Assert.Empty(_triage.Saved);
    }

    [Fact]
    public async Task Turning_off_saves_immediately_without_asking()
    {
        _triage.Save(new SmartTriageAccountSettings(Mail.Work, true, 50));
        _triage.Saved.Clear();
        SmartTriagePageViewModel page = await OpenAsync();
        Assert.True(page.Accounts[0].Enabled);
        Assert.Equal("50", page.Accounts[0].LimitText);

        page.Accounts[0].Enabled = false;

        Assert.Empty(_harness.Dialogs.Shown);
        Assert.Equal(new SmartTriageAccountSettings(Mail.Work, false, 50), Assert.Single(_triage.Saved));
    }

    [Fact]
    public async Task Daily_limits_are_validated_and_saved()
    {
        SmartTriagePageViewModel page = await OpenAsync();
        SmartTriageAccountRowViewModel row = page.Accounts[0];

        row.LimitText = "0";
        row.CostText = "-1";
        Assert.Equal("請輸入不小於 1 的整數。", row.LimitError);
        Assert.Equal("請輸入不小於 0 的金額，或留空。", row.CostError);
        Assert.False(row.SaveLimitsCommand.CanExecute(null));

        row.LimitText = "30";
        row.CostText = "0.5";
        row.SaveLimitsCommand.Execute(null);

        Assert.Equal(new SmartTriageAccountSettings(Mail.Work, false, 30, 0.5m), Assert.Single(_triage.Saved));
        Assert.Equal("已儲存。", row.Message);
    }

    [Fact]
    public async Task A_failed_save_is_explained_and_the_settings_stay_as_they_were()
    {
        SmartTriagePageViewModel page = await OpenAsync();
        _triage.NextFailure = new IOException("locked");

        page.Accounts[0].LimitText = "10";
        page.Accounts[0].SaveLimitsCommand.Execute(null);

        Assert.Equal("無法儲存設定。", page.Accounts[0].Message);
        Assert.Single(_harness.Failures);
        Assert.Equal(200, _triage.ForAccount(Mail.Work).DailyMessageLimit);
    }

    [Fact]
    public async Task Todays_status_shows_the_count_the_cost_and_why_processing_stopped()
    {
        _results.Today.Add(new SmartTriageDay(Mail.Work, new DateOnly(2026, 12, 24), 200, 0.42m, 0, SmartTriageStop.MessageLimit, 1, null));
        _results.Today.Add(new SmartTriageDay(Mail.Personal, new DateOnly(2026, 12, 24), 0, 0m, 0, null, 0, SmartTriageBlock.ConsentRequired));

        SmartTriagePageViewModel page = await OpenAsync();

        Assert.Equal("今天：已處理 200 封，費用 US$0.42", page.Accounts[0].StatusText);
        Assert.Equal("已達每日封數上限：今天之後到達的郵件不再處理，明天恢復。 今天有 1 封處理失敗。", page.Accounts[0].StatusNote);
        Assert.Equal("今天：已處理 0 封，費用 US$0.00", page.Accounts[1].StatusText);
        Assert.StartsWith("今天有郵件沒有處理：遠端的供應者還沒有外傳的同意。", page.Accounts[1].StatusNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_model_is_chosen_in_features_and_budget()
    {
        SmartTriagePageViewModel page = await OpenAsync();

        page.OpenFeaturesCommand.Execute(null);

        Assert.Equal([AiSettingsPageIds.Features], _harness.ShownPages);
        Assert.True(AiSettingsPageIds.OrderOf(AiSettingsPageIds.Features) < AiSettingsPageIds.OrderOf(AiSettingsPageIds.SmartTriage));
        Assert.True(AiSettingsPageIds.OrderOf(AiSettingsPageIds.SmartTriage) < AiSettingsPageIds.OrderOf(AiSettingsPageIds.DataSharing));
    }

    private async Task<SmartTriagePageViewModel> OpenAsync()
    {
        var page = new SmartTriagePageViewModel(_harness.Services, _harness.Context, _triage, _results, _directory);
        await page.LoadAsync();
        return page;
    }
}
