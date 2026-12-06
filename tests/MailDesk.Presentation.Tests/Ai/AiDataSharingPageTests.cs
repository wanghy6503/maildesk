using MailDesk.Core.Ai;
using MailDesk.Presentation.Ai;

namespace MailDesk.Presentation.Tests.Ai;

/// <summary>「資料外傳」分頁：每個功能送出什麼到哪個端點，已同意的供應者與撤回。</summary>
public sealed class AiDataSharingPageTests : IDisposable
{
    private readonly AiHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task The_overview_lists_every_feature_with_its_trigger_content_endpoint_and_location()
    {
        AiProviderSettings local = _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Ollama", "http://127.0.0.1:11434/v1", null);
        AiProviderSettings remote = _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Example AI", "https://ai.example.com/v1", "key-for-tests-0001");
        AiModelProfile localModel = _harness.Settings.SeedModel(local.Id, "local-model", makeDefault: true);
        AiModelProfile remoteModel = _harness.Settings.SeedModel(remote.Id, "remote-model");
        _harness.Settings.SetAction(AiAction.Translate, remoteModel.Id, AiEffort.Low);

        AiDataSharingPageViewModel page = await OpenAsync();

        Assert.Equal(AiActions.All, page.Flows.Select(row => row.Action));
        AiDataFlowRow summarize = Row(page, AiAction.Summarize);
        Assert.Equal(("摘要", "手動", "郵件的標頭（寄件者、收件者、日期、主旨、附件檔名）與內文、你在郵件中選取的文字", "127.0.0.1（Ollama）", "本機"),
            (summarize.Feature, summarize.Trigger, summarize.Content, summarize.Endpoint, summarize.Location));
        AiDataFlowRow translate = Row(page, AiAction.Translate);
        Assert.Equal(("ai.example.com（Example AI）", "遠端"), (translate.Endpoint, translate.Location));
        Assert.Equal("背景（預設關閉）", Row(page, AiAction.SmartTriage).Trigger);
        Assert.Equal("你輸入的指示、問題或描述", Row(page, AiAction.NaturalLanguageSearch).Content);
        Assert.Equal("你輸入的指示、問題或描述、信箱工具取得的郵件資料", Row(page, AiAction.AskMailbox).Content);
        Assert.Equal("已產生的郵件重點", Row(page, AiAction.DailyBriefing).Content);
        Assert.Equal(localModel.Id, _harness.Settings.Current.DefaultModel);
    }

    [Fact]
    public async Task Without_ai_every_feature_says_its_endpoint_is_not_set_up()
    {
        AiDataSharingPageViewModel page = await OpenAsync();

        Assert.All(page.Flows, row => Assert.Equal(("尚未設定", "—"), (row.Endpoint, row.Location)));
        Assert.Equal("還沒有同意任何遠端供應者。第一次以遠端供應者執行 AI 時會詢問。", page.ConsentsEmptyText);
    }

    [Fact]
    public async Task Consented_providers_are_listed_with_lapsed_consent_marked_and_can_be_revoked()
    {
        AiProviderSettings example = _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Example AI", "https://ai.example.com/v1", "key-for-tests-0001");
        _harness.Settings.GrantConsent(example.Id);
        AiProviderSettings other = _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Other AI", "https://other.example.org/v1", "key-for-tests-0002");
        _harness.Settings.GrantConsent(other.Id);
        _harness.Settings.SetApiKey(other.Id, "key-for-tests-0003");
        _harness.Settings.Calls.Clear();

        AiDataSharingPageViewModel page = await OpenAsync();

        Assert.Equal(["Example AI", "Other AI"], page.Consents.Select(row => row.Name));
        AiConsentRowViewModel valid = page.Consents[0];
        Assert.Equal(("ai.example.com", "有效", true), (valid.Host, valid.StatusText, valid.IsValid));
        Assert.StartsWith("同意於 2026", valid.GrantedText, StringComparison.Ordinal);
        Assert.Equal("已失效：端點的來源或金鑰在同意之後改變了", page.Consents[1].StatusText);

        valid.RevokeCommand.Execute(null);

        Assert.Equal(["RevokeConsent"], _harness.Settings.Calls);
        Assert.Null(_harness.Settings.Current.FindProvider(example.Id)!.Consent);
        Assert.Equal(["Other AI"], page.Consents.Select(row => row.Name));
        Assert.Equal("已撤回對「Example AI」的同意；下一次以它執行 AI 時會再詢問。", page.Message);
    }

    [Fact]
    public async Task A_provider_set_to_confirm_each_send_says_so_and_local_providers_need_no_consent()
    {
        AiProviderSettings remote = _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Example AI", "https://ai.example.com/v1", null);
        _harness.Settings.GrantConsent(remote.Id);
        _harness.Settings.UpdateProvider(remote.Id, "Example AI", "https://ai.example.com/v1", confirmEachSend: true);
        AiProviderSettings local = _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", null);
        _harness.Settings.Replace(settings => settings with
        {
            Providers = [.. settings.Providers.Select(provider => provider.Id == local.Id ? provider with { Consent = new AiConsentRecord("http://127.0.0.1:11434", null, DateTimeOffset.UnixEpoch) } : provider)],
        });

        AiDataSharingPageViewModel page = await OpenAsync();

        AiConsentRowViewModel row = Assert.Single(page.Consents);
        Assert.Equal("Example AI", row.Name);
        Assert.Equal("每次送出前確認", row.EachSendText);
    }

    [Fact]
    public async Task The_overview_follows_setting_changes()
    {
        AiDataSharingPageViewModel page = await OpenAsync();
        Assert.Equal("尚未設定", Row(page, AiAction.Summarize).Endpoint);

        AiProviderSettings local = _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Ollama", "http://127.0.0.1:11434/v1", null);
        AiModelProfile model = _harness.Settings.AddModel(new AiModelProfileDraft(local.Id, "local-model", null, 8_192, 2_048, AiModelCapabilities.Streaming));
        _harness.Settings.SetDefaultModel(model.Id);

        Assert.Equal("127.0.0.1（Ollama）", Row(page, AiAction.Summarize).Endpoint);
    }

    private static AiDataFlowRow Row(AiDataSharingPageViewModel page, AiAction action) => page.Flows.Single(row => row.Action == action);

    private async Task<AiDataSharingPageViewModel> OpenAsync()
    {
        var page = new AiDataSharingPageViewModel(_harness.Services, _harness.Context);
        await page.LoadAsync();
        return page;
    }
}
