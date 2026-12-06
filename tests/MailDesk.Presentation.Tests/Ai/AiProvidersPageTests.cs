using System.Reflection;
using MailDesk.Core.Ai;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Tests.Ai;

/// <summary>「供應者與模型」分頁：範本、基底網址、金鑰只在機密儲存、來源改變、模型清單與手動填寫、輸出上限、連線測試。</summary>
public sealed class AiProvidersPageTests : IDisposable
{
    private const string Key = "key-for-tests-0001";
    private const string NewKey = "key-for-tests-0002";

    private readonly AiHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task The_claude_template_brings_its_name_and_address_and_asks_for_a_key()
    {
        AiProvidersPageViewModel page = await OpenAsync();

        await page.NewProviderAsync(Template(page, "claude"));

        AiProviderEditorViewModel editor = page.Provider!;
        Assert.True(editor.IsNew);
        Assert.Equal(AiProviderKind.Anthropic, editor.Kind);
        Assert.Equal("Claude", editor.Name);
        Assert.Equal("https://claude.example.com", editor.BaseAddress);
        Assert.Equal("會保存為 https://claude.example.com（遠端）。", editor.AddressPreview);
        Assert.True(editor.ShowsKeyEntry);
        Assert.StartsWith("這個服務需要金鑰。", editor.KeyHint, StringComparison.Ordinal);
        Assert.Null(editor.KeyStatusText);
        Assert.False(page.ShowsModels);
    }

    [Fact]
    public async Task The_ollama_template_is_a_local_endpoint_that_needs_no_key()
    {
        AiProvidersPageViewModel page = await OpenAsync();

        await page.NewProviderAsync(Template(page, "ollama"));

        AiProviderEditorViewModel editor = page.Provider!;
        Assert.Equal(AiProviderKind.OpenAiCompatible, editor.Kind);
        Assert.Equal("http://127.0.0.1:11434/v1", editor.BaseAddress);
        Assert.Equal("會保存為 http://127.0.0.1:11434/v1（本機）。", editor.AddressPreview);
        Assert.StartsWith("本機端點可以不需要金鑰", editor.KeyHint, StringComparison.Ordinal);

        page.SaveProviderCommand.Execute(null);

        AiProviderSettings saved = Assert.Single(_harness.Settings.Current.Providers);
        Assert.True(saved.IsLocal);
        Assert.Null(saved.ApiKey);
        Assert.Equal("沒有金鑰", page.Provider!.KeyStatusText);
        Assert.True(page.ShowsModels);
    }

    [Fact]
    public async Task The_blank_openai_compatible_template_cannot_be_saved_until_it_has_a_base_address()
    {
        AiProvidersPageViewModel page = await OpenAsync();

        await page.NewProviderAsync(Template(page, "openai-compatible"));

        AiProviderEditorViewModel editor = page.Provider!;
        Assert.Equal("OpenAI 相容", editor.Name);
        Assert.Equal(string.Empty, editor.BaseAddress);
        Assert.Equal("請輸入端點的基底網址。", editor.AddressError);
        Assert.False(page.SaveProviderCommand.CanExecute(null));

        editor.BaseAddress = "https://ai.example.com/v1/";

        Assert.Null(editor.AddressError);
        Assert.Equal("會保存為 https://ai.example.com/v1（遠端）。", editor.AddressPreview);
        Assert.True(page.SaveProviderCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("http://ai.example.com/v1", AiEndpointAddressError.InsecureRemote)]
    [InlineData("https://user:secret@ai.example.com/v1", AiEndpointAddressError.UserInfo)]
    [InlineData("https://ai.example.com/v1?version=2", AiEndpointAddressError.Query)]
    [InlineData("https://ai.example.com/v1#models", AiEndpointAddressError.Fragment)]
    [InlineData("ai.example.com/v1", AiEndpointAddressError.NotAbsolute)]
    [InlineData("ftp://ai.example.com", AiEndpointAddressError.UnsupportedScheme)]
    public async Task A_rejected_base_address_explains_why_and_cannot_be_saved(string address, AiEndpointAddressError error)
    {
        AiProvidersPageViewModel page = await OpenAsync();
        await page.NewProviderAsync(Template(page, "openai-compatible"));

        page.Provider!.BaseAddress = address;

        Assert.Equal(AiText.AddressError(error), page.Provider.AddressError);
        Assert.Null(page.Provider.AddressPreview);
        Assert.False(page.SaveProviderCommand.CanExecute(null));
    }

    [Fact]
    public void A_remote_http_address_is_explained_in_terms_of_mail_content_and_the_key_leaving_the_computer()
    {
        Assert.Equal(
            "遠端的端點必須使用 https：http 會讓郵件內容與金鑰以明文離開這台電腦。只有本機（127.0.0.1、::1、localhost）可以使用 http。",
            AiText.AddressError(AiEndpointAddressError.InsecureRemote));
    }

    [Fact]
    public async Task A_new_provider_keeps_its_key_only_in_the_secret_store_and_the_interface_never_shows_it()
    {
        AiProvidersPageViewModel page = await OpenAsync();
        await page.NewProviderAsync(Template(page, "openai-compatible"));
        AiProviderEditorViewModel editor = page.Provider!;
        editor.Name = "Example AI";
        editor.BaseAddress = "https://ai.example.com/v1";
        var input = new FakeKeyInput();
        input.Type(editor, Key);

        page.SaveProviderCommand.Execute(null);

        AiProviderSettings saved = Assert.Single(_harness.Settings.Current.Providers);
        Assert.Equal(Key, _harness.Settings.Secrets[saved.ApiKey!.Value]);
        Assert.Equal(AiKeyState.Bound, saved.KeyState);
        Assert.NotEmpty(_harness.Settings.SavedSettings);
        Assert.All(_harness.Settings.SavedSettings, json => Assert.DoesNotContain(Key, json, StringComparison.Ordinal));
        Assert.All(_harness.Settings.Calls, call => Assert.DoesNotContain(Key, call, StringComparison.Ordinal));

        // 欄位只被讀取一次並隨即清除；之後介面只顯示「已設定」與「更換金鑰」
        Assert.Equal(1, input.Reads);
        Assert.Equal(string.Empty, input.Text);
        Assert.Equal("金鑰已設定", page.Provider!.KeyStatusText);
        Assert.Equal("更換金鑰", page.Provider.StartKeyEntryLabel);
        Assert.False(page.Provider.ShowsKeyEntry);
        AssertNoTextContains(page, Key);
        AssertNoTextContains(page.Provider, Key);
        AssertNoTextContains(page.Providers.Single(), Key);
    }

    [Fact]
    public async Task Replacing_a_key_saves_a_new_secret_reads_the_field_once_and_clears_it()
    {
        _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Example AI", "https://ai.example.com/v1", Key);
        AiProvidersPageViewModel page = await OpenAsync();
        AiProviderEditorViewModel editor = page.Provider!;
        Assert.False(editor.ShowsKeyEntry);
        Assert.False(editor.SaveKeyCommand.CanExecute(null));

        editor.StartKeyEntryCommand.Execute(null);
        var input = new FakeKeyInput();
        input.Type(editor, NewKey);
        editor.SaveKeyCommand.Execute(null);

        Assert.Equal([NewKey], _harness.Settings.Secrets.Values);
        Assert.Equal(1, input.Reads);
        Assert.Equal(string.Empty, input.Text);
        Assert.False(editor.IsEnteringKey);
        Assert.Equal("金鑰已儲存。下一次以這個供應者執行時會再詢問資料外傳的同意。", editor.KeyMessage);
        Assert.All(_harness.Settings.SavedSettings, json => Assert.DoesNotContain(NewKey, json, StringComparison.Ordinal));
        AssertNoTextContains(editor, NewKey);
    }

    [Fact]
    public async Task Removing_a_key_asks_first_and_deletes_it_from_the_secret_store()
    {
        _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Example AI", "https://ai.example.com/v1", Key);
        AiProvidersPageViewModel page = await OpenAsync();

        Task removing = page.Provider!.RemoveKeyCommand.ExecuteAsync(null);
        Assert.Equal("移除金鑰？", _harness.Dialogs.Shown[^1].Dialog.Title);
        Assert.Equal(ConfirmationChoice.Cancel, _harness.Dialogs.Shown[^1].Dialog.DefaultChoice);
        _harness.Answer(ConfirmationChoice.Primary);
        await removing;

        Assert.Empty(_harness.Settings.Secrets);
        Assert.Equal("沒有金鑰", page.Provider.KeyStatusText);
        Assert.Equal("設定金鑰", page.Provider.StartKeyEntryLabel);
    }

    [Fact]
    public async Task Changing_the_origin_explains_that_consent_and_the_key_lapse_and_the_key_can_be_kept_explicitly()
    {
        AiProviderSettings provider = _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Example AI", "https://ai.example.com/v1", Key);
        _harness.Settings.GrantConsent(provider.Id);
        AiProvidersPageViewModel page = await OpenAsync();
        AiProviderEditorViewModel editor = page.Provider!;
        Assert.Null(editor.OriginChangeNotice);

        // 只改路徑不改來源：金鑰與同意都還有效
        editor.BaseAddress = "https://ai.example.com/v2";
        Assert.Null(editor.OriginChangeNotice);

        editor.BaseAddress = "https://gateway.example.net/v1";
        Assert.Equal(
            "端點的來源會從 https://ai.example.com 改為 https://gateway.example.net：儲存之後，原本的資料外傳同意失效，原本的金鑰也不會再送出，需要重新輸入金鑰或確認沿用。",
            editor.OriginChangeNotice);

        page.SaveProviderCommand.Execute(null);

        AiProviderSettings changed = _harness.Settings.Current.Providers.Single();
        Assert.Equal(AiKeyState.NeedsConfirmation, changed.KeyState);
        Assert.False(changed.HasValidConsent);
        AiProviderEditorViewModel saved = page.Provider!;
        Assert.Equal("金鑰需要重新輸入或確認沿用", saved.KeyStatusText);
        Assert.Equal(
            "端點的來源在保存金鑰之後改變了，原本的金鑰不會送出。請輸入新的金鑰，或確認在 https://gateway.example.net 沿用原本的金鑰。",
            saved.KeyConfirmationNotice);
        Assert.True(saved.ConfirmKeyCommand.CanExecute(null));

        saved.ConfirmKeyCommand.Execute(null);

        changed = _harness.Settings.Current.Providers.Single();
        Assert.Equal(AiKeyState.Bound, changed.KeyState);
        Assert.False(changed.HasValidConsent);
        Assert.Null(page.Provider!.KeyConfirmationNotice);
        Assert.Equal("已確認沿用金鑰。下一次以這個供應者執行時會再詢問資料外傳的同意。", page.Provider.KeyMessage);
    }

    [Fact]
    public async Task Re_entering_the_key_after_an_origin_change_binds_it_to_the_new_origin()
    {
        AiProviderSettings provider = _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Example AI", "https://ai.example.com/v1", Key);
        _harness.Settings.UpdateProvider(provider.Id, "Example AI", "https://gateway.example.net/v1", confirmEachSend: false);
        AiProvidersPageViewModel page = await OpenAsync();
        AiProviderEditorViewModel editor = page.Provider!;
        Assert.NotNull(editor.KeyConfirmationNotice);

        editor.StartKeyEntryCommand.Execute(null);
        new FakeKeyInput().Type(editor, NewKey);
        editor.SaveKeyCommand.Execute(null);

        Assert.Equal(AiKeyState.Bound, _harness.Settings.Current.Providers.Single().KeyState);
        Assert.Equal([NewKey], _harness.Settings.Secrets.Values);
        Assert.Null(editor.KeyConfirmationNotice);
    }

    [Fact]
    public async Task When_the_endpoint_cannot_list_models_the_page_says_the_identifier_can_be_typed()
    {
        _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Example AI", "https://ai.example.com/v1", Key);
        AiProvidersPageViewModel page = await OpenAsync();

        await page.ListModelsAsync();

        Assert.Equal("這個端點不支援列出模型；請手動填寫模型識別碼。", page.ModelListText);
        Assert.Empty(page.AvailableModels);
        Assert.Equal(["ListModels Example AI"], _harness.Gateway.Calls);
    }

    [Fact]
    public async Task A_listed_model_or_a_typed_identifier_opens_a_new_model_profile_with_conservative_defaults()
    {
        _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Example AI", "https://ai.example.com/v1", Key);
        _harness.Gateway.ListModels = _ => new AiModelListResult(true, [new AiModelInfo("model-b", null), new AiModelInfo("model-a", "Model A")]);
        AiProvidersPageViewModel page = await OpenAsync();

        await page.ListModelsAsync();
        Assert.Equal(["model-a", "model-b"], page.AvailableModels);
        Assert.Equal("取得 2 個模型。從清單選一個，或手動填寫。", page.ModelListText);

        page.NewModelId = "local-model-7b";
        await page.AddModelCommand.ExecuteAsync(null);

        AiModelEditorViewModel model = page.Model!;
        Assert.True(model.IsNew);
        Assert.Equal("local-model-7b", model.ModelId);
        Assert.Equal("8192", model.ContextWindowText);
        Assert.Equal("2048", model.MaxOutputTokensText);
        Assert.True(model.Streaming);
        Assert.False(model.UsageReporting);
        Assert.Equal("未知的模型：使用保守的預設值，請依端點的說明修改。", model.KnownModelText);
        Assert.False(model.CanTest);
    }

    [Fact]
    public async Task A_failed_model_list_names_the_reason_and_manual_entry_still_works()
    {
        _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Example AI", "https://ai.example.com/v1", Key);
        _harness.Gateway.ListModelsFailure = new AiGatewayException(new AiFailure(AiFailureReason.Authentication));
        AiProvidersPageViewModel page = await OpenAsync();

        await page.ListModelsAsync();

        Assert.Equal("無法取得模型清單：驗證失敗：金鑰無效或已過期。仍然可以手動填寫模型識別碼。", page.ModelListText);
        page.NewModelId = "typed-model";
        Assert.True(page.AddModelCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_first_model_profile_becomes_the_default_model_so_ai_is_ready()
    {
        _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", null);
        AiProvidersPageViewModel page = await OpenAsync();
        page.NewModelId = "local-model-7b";
        await page.AddModelCommand.ExecuteAsync(null);

        page.SaveModelCommand.Execute(null);

        AiModelProfile saved = Assert.Single(_harness.Settings.Current.Models);
        Assert.Equal(saved.Id, _harness.Settings.Current.DefaultModel);
        Assert.True(_harness.Settings.Current.IsConfigured);
        Assert.Equal("「local-model-7b」是預設模型，AI 已可以使用。", page.Message);
        Assert.Same(page.Models.Single(), page.SelectedModel);
        Assert.False(page.Model!.IsNew);
        Assert.Equal("版本 1（任何修改都讓版本加一，先前的快取結果不會再被使用）", page.Model.VersionText);
    }

    [Fact]
    public async Task A_known_model_starts_with_its_large_output_limit_which_is_explained_and_easy_to_lower()
    {
        AiProvidersPageViewModel page = await OpenAsync();
        await page.NewProviderAsync(Template(page, "claude"));
        new FakeKeyInput().Type(page.Provider!, Key);
        page.SaveProviderCommand.Execute(null);
        Assert.Equal(["claude-opus-5-5（品質）", "claude-haiku-5-5（大量與低延遲）"], page.SuggestedModels.Select(suggestion => suggestion.Text));

        await page.AddSuggestedModelCommand.ExecuteAsync(page.SuggestedModels[0]);

        AiModelEditorViewModel model = page.Model!;
        Assert.Equal("claude-opus-5-5", model.ModelId);
        Assert.Equal("64000", model.MaxOutputTokensText);
        Assert.True(model.ShowsHighOutputNotice);
        Assert.Equal(
            "每次呼叫在送出前以 64,000 個輸出 token 估計預算。以這個模型的單價，輸出部分最多約 US$1.28。",
            model.OutputEstimateText);
        Assert.Equal(
            "這個上限遠高於摘要、翻譯與一般回覆需要的量：預算的估計會偏大，接近上限時任務容易被判為預算不足。建議調低到 8,000。",
            model.HighOutputNotice);
        Assert.Equal("改為 8,000", model.UseSuggestedOutputLabel);

        model.UseSuggestedOutputCommand.Execute(null);

        Assert.Equal("8000", model.MaxOutputTokensText);
        Assert.False(model.ShowsHighOutputNotice);
        Assert.Equal("每次呼叫在送出前以 8,000 個輸出 token 估計預算。以這個模型的單價，輸出部分最多約 US$0.16。", model.OutputEstimateText);

        page.SaveModelCommand.Execute(null);

        Assert.Contains("AddModel claude-opus-5-5 8000", _harness.Settings.Calls);
        Assert.Equal(["claude-haiku-5-5（大量與低延遲）"], page.SuggestedModels.Select(suggestion => suggestion.Text));
    }

    [Fact]
    public async Task Model_fields_are_validated_before_they_can_be_saved()
    {
        AiProvidersPageViewModel page = await OpenWithModelAsync();
        AiModelEditorViewModel model = page.Model!;

        model.MaxOutputTokensText = "0";
        Assert.Equal("請輸入大於 0 的整數。", model.MaxOutputTokensError);
        model.MaxOutputTokensText = "300000";
        Assert.Equal("輸出上限不能超過 context 上限。", model.MaxOutputTokensError);
        model.MaxOutputTokensText = "2000";
        model.InputPriceText = "1.5";
        Assert.Equal("輸入與輸出的單價要同時填寫或同時留空。", model.PriceError);
        model.OutputPriceText = "-1";
        Assert.Equal("單價必須是不小於 0 的數字，或留空。", model.PriceError);
        Assert.False(page.SaveModelCommand.CanExecute(null));

        model.OutputPriceText = "6";
        Assert.Null(model.PriceError);
        page.SaveModelCommand.Execute(null);

        AiModelProfile saved = _harness.Settings.Current.Models.Single();
        Assert.Equal(2000, saved.MaxOutputTokens);
        Assert.Equal(1.5m, saved.InputPricePerMillion);
        Assert.Equal(2, saved.Version);
    }

    [Fact]
    public async Task The_connection_test_only_asks_the_gateway_to_test_the_saved_profile_and_shows_the_result()
    {
        AiProvidersPageViewModel page = await OpenWithModelAsync();

        await page.Model!.TestCommand.ExecuteAsync(null);

        Assert.Equal(["TestConnection local-model"], _harness.Gateway.Calls);
        Assert.True(page.Model.TestSucceeded);
        Assert.Equal("連線成功。延遲 230 毫秒；回應的模型：test-model-2026；有回報用量。", page.Model.TestResultText);
        Assert.StartsWith("連線測試只送出固定的一句文字，不含任何郵件內容", page.Model.TestNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_model_explains_that_the_endpoint_path_may_lack_v1()
    {
        _harness.Gateway.TestConnection = _ => new AiConnectionTestResult(false, TimeSpan.FromMilliseconds(90), null, false, null, new AiFailure(AiFailureReason.ModelNotFound) { StatusCode = 404 });
        AiProvidersPageViewModel page = await OpenWithModelAsync();

        await page.Model!.TestCommand.ExecuteAsync(null);

        Assert.False(page.Model.TestSucceeded);
        Assert.Equal("連線測試失敗：找不到模型。請確認模型識別碼；端點的路徑也可能不正確，例如少了 /v1。", page.Model.TestResultText);
    }

    [Fact]
    public async Task The_connection_test_reports_a_success_without_usage_and_is_unavailable_while_there_are_unsaved_changes()
    {
        _harness.Gateway.TestConnection = _ => new AiConnectionTestResult(true, TimeSpan.FromSeconds(2.5), null, false, AiFinishReason.EndTurn, null);
        AiProvidersPageViewModel page = await OpenWithModelAsync();
        AiModelEditorViewModel model = page.Model!;

        await model.TestCommand.ExecuteAsync(null);
        Assert.Equal("連線成功。延遲 2.5 秒；回應的模型：未回報；沒有回報用量（這個模型的費用會是未知）。", model.TestResultText);

        model.DisplayName = "Renamed";
        Assert.False(model.CanTest);
        Assert.False(model.TestCommand.CanExecute(null));
    }

    [Fact]
    public async Task Leaving_a_provider_with_unsaved_changes_asks_and_cancel_keeps_the_edit()
    {
        _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "First", "https://first.example.com/v1", null);
        _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Second", "https://second.example.org/v1", null);
        AiProvidersPageViewModel page = await OpenAsync();
        page.Provider!.Name = "First renamed";

        Task<bool> change = page.ChangeProviderAsync(page.Providers[1]);
        Assert.Equal("要儲存變更嗎？", _harness.Dialogs.Shown[^1].Dialog.Title);
        _harness.Answer(ConfirmationChoice.Cancel);

        Assert.False(await change);
        Assert.Same(page.Providers[0], page.SelectedProvider);
        Assert.Equal("First renamed", page.Provider.Name);

        change = page.ChangeProviderAsync(page.Providers[1]);
        _harness.Answer(ConfirmationChoice.Secondary);

        Assert.True(await change);
        Assert.Equal("Second", page.Provider!.Name);
        Assert.Equal("First", _harness.Settings.Current.Providers[0].Name);
    }

    [Fact]
    public async Task Choosing_save_when_leaving_saves_the_edit_first()
    {
        _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "First", "https://first.example.com/v1", null);
        AiProvidersPageViewModel page = await OpenAsync();
        page.Provider!.Name = "First renamed";

        Task<bool> leaving = page.ConfirmLeaveAsync();
        _harness.Answer(ConfirmationChoice.Primary);

        Assert.True(await leaving);
        Assert.Equal("First renamed", _harness.Settings.Current.Providers.Single().Name);
    }

    [Fact]
    public async Task Deleting_a_provider_asks_first_and_removes_its_models_and_the_default()
    {
        AiProvidersPageViewModel page = await OpenWithModelAsync();

        Task deleting = page.DeleteProviderAsync();
        Assert.Equal("刪除供應者「Local」？", _harness.Dialogs.Shown[^1].Dialog.Title);
        Assert.Equal(ConfirmationChoice.Cancel, _harness.Dialogs.Shown[^1].Dialog.DefaultChoice);
        _harness.Answer(ConfirmationChoice.Primary);
        await deleting;

        Assert.Empty(_harness.Settings.Current.Providers);
        Assert.Empty(_harness.Settings.Current.Models);
        Assert.Null(_harness.Settings.Current.DefaultModel);
        Assert.Null(page.Provider);
        Assert.Equal("還沒有任何供應者。從範本新增：Claude、OpenAI 相容或 Ollama。", page.EmptyText);
    }

    [Fact]
    public async Task A_provider_deleted_elsewhere_closes_its_editor_and_says_so()
    {
        AiProviderSettings provider = _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Example AI", "https://ai.example.com/v1", null);
        AiProvidersPageViewModel page = await OpenAsync();

        _harness.Settings.RemoveProvider(provider.Id);

        Assert.Null(page.Provider);
        Assert.Empty(page.Providers);
        Assert.Equal("這個項目已經不存在，清單已重新整理。", page.Message);
    }

    [Fact]
    public async Task A_save_that_cannot_be_written_keeps_the_editor_and_explains()
    {
        _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Example AI", "https://ai.example.com/v1", null);
        AiProvidersPageViewModel page = await OpenAsync();
        page.Provider!.Name = "Renamed";
        _harness.Settings.NextWriteFailure = new IOException("The settings file is locked.");

        Assert.False(page.SaveProvider());

        Assert.Equal("無法完成這個動作。請再試一次。", page.Message);
        Assert.Equal("Renamed", page.Provider.Name);
        Assert.True(page.Provider.IsDirty);
        Assert.IsType<IOException>(Assert.Single(_harness.Failures));
    }

    private static AiTemplateOption Template(AiProvidersPageViewModel page, string id) => page.Templates.Single(template => template.Template.Id == id);

    /// <summary>沒有任何公開的文字屬性包含 <paramref name="secret"/>：介面不回顯金鑰。</summary>
    private static void AssertNoTextContains(object target, string secret)
    {
        foreach (PropertyInfo property in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.PropertyType == typeof(string) && property.GetIndexParameters().Length == 0)
            {
                Assert.DoesNotContain(secret, (string?)property.GetValue(target) ?? string.Empty, StringComparison.Ordinal);
            }
        }
    }

    private async Task<AiProvidersPageViewModel> OpenAsync()
    {
        var page = new AiProvidersPageViewModel(_harness.Services, _harness.Context);
        await page.LoadAsync();
        return page;
    }

    /// <summary>一個本機供應者與它的一個模型設定檔（預設模型），分頁選取它們。</summary>
    private async Task<AiProvidersPageViewModel> OpenWithModelAsync()
    {
        AiProviderSettings provider = _harness.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", null);
        _harness.Settings.SeedModel(provider.Id, "local-model", makeDefault: true);
        AiProvidersPageViewModel page = await OpenAsync();
        Assert.True(await page.ChangeModelAsync(page.Models.Single()));
        _harness.Gateway.Calls.Clear();
        return page;
    }
}
