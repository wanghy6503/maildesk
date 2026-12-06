using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;

namespace MailDesk.Presentation.Ai;

/// <summary>
/// 一個模型設定檔的編輯器：模型識別碼、顯示名稱、context 與輸出上限、能力、可送的參數與選填的單價，以及連線測試。
/// 新增時的預設值來自能力表（已知的模型）或保守的預設（未知的模型）；以「儲存」寫入，任何實際的修改都讓版本加一。
/// </summary>
/// <remarks>
/// 輸出上限直接影響送出前的預算估計（估計的輸入加上這個上限），所以它緊接在模型識別碼之後，
/// <see cref="OutputEstimateText"/> 說明以目前的上限估計的量，上限偏高時 <see cref="UseSuggestedOutputCommand"/> 一鍵調低。
/// </remarks>
public sealed class AiModelEditorViewModel : ObservableObject
{
    /// <summary>輸出上限超過這個值時提示它會讓預算估計偏大。</summary>
    public const int HighOutputTokens = 16_000;

    /// <summary>建議的輸出上限：摘要、翻譯與一般的回覆都足夠。</summary>
    public const int SuggestedOutputTokens = 8_000;

    private readonly AiSettingsServices _services;
    private readonly AiProviderSettings _provider;
    private readonly AiKnownModel? _known;
    private readonly bool _alwaysDirty;
    private AiModelProfile? _saved;
    private AiModelProfileDraft _initial;
    private string _modelId = string.Empty;
    private string _displayName = string.Empty;
    private string _contextWindowText = string.Empty;
    private string _maxOutputTokensText = string.Empty;
    private bool _streaming;
    private bool _structuredOutput;
    private bool _toolUse;
    private bool _usageReporting;
    private AiOption<AiTokenLimitField> _tokenLimitField;
    private bool _supportsEffort;
    private bool _refusalFallback;
    private string _inputPriceText = string.Empty;
    private string _outputPriceText = string.Empty;
    private string? _saveError;
    private bool _isTesting;
    private string? _testResultText;
    private bool? _testSucceeded;

    /// <param name="services">設定服務與閘道（連線測試）。</param>
    /// <param name="provider">模型設定檔的供應者。</param>
    /// <param name="saved">已保存的模型設定檔；新增時為 <see langword="null"/>。</param>
    /// <param name="draft">欄位的初始值。</param>
    internal AiModelEditorViewModel(AiSettingsServices services, AiProviderSettings provider, AiModelProfile? saved, AiModelProfileDraft draft)
    {
        _services = services;
        _provider = provider;
        _saved = saved;
        _alwaysDirty = saved is null;
        _known = services.Catalog.FindModel(provider.Kind, saved?.ModelId ?? draft.ModelId);
        TokenLimitFields = [.. Enum.GetValues<AiTokenLimitField>().Select(field => new AiOption<AiTokenLimitField>(field, AiStrings.Get("TokenLimitField." + field)))];
        _tokenLimitField = TokenLimitFields[0];
        _initial = draft;
        Load(draft);
        TestCommand = new AsyncRelayCommand(TestAsync, () => CanTest);
        UseSuggestedOutputCommand = new RelayCommand(
            () => MaxOutputTokensText = SuggestedOutputTokens.ToString(CultureInfo.CurrentCulture),
            () => ShowsHighOutputNotice);
    }

    /// <summary>還沒有保存的新模型設定檔。</summary>
    public bool IsNew => _saved is null;

    /// <summary>已保存的模型設定檔的識別碼；新增時為 <see langword="null"/>。</summary>
    public AiModelProfileId? Profile => _saved?.Id;

    public AiProviderId Provider => _provider.Id;

    /// <summary>Anthropic 的模型：推理強度與「拒絕時改用建議的模型」可以設定，輸出上限的欄位不適用。</summary>
    public bool IsAnthropic => _provider.Kind == AiProviderKind.Anthropic;

    /// <summary>編輯器的標題。</summary>
    public string Heading => _saved is { } saved ? saved.DisplayName : AiStrings.Get("Model.NewHeading");

    /// <summary>已保存的版本（任何修改都加一；它是快取鍵的一部分）；新增時為 <see langword="null"/>。</summary>
    public string? VersionText => _saved is { } saved ? AiStrings.Format("Model.Version", saved.Version) : null;

    /// <summary>預設值的來源：能力表中的已知模型，或保守的預設值。</summary>
    public string KnownModelText => _known is { } known
        ? AiStrings.Format("Model.Known", known.DisplayName, AiText.Tokens(known.MaxOutputTokens))
        : AiStrings.Get("Model.Unknown");

    public string ModelIdLabel { get; } = AiStrings.Get("Model.ModelId");

    public string DisplayNameLabel { get; } = AiStrings.Get("Model.DisplayName");

    public string ContextWindowLabel { get; } = AiStrings.Get("Model.ContextWindow");

    public string MaxOutputTokensLabel { get; } = AiStrings.Get("Model.MaxOutputTokens");

    /// <summary>輸出上限的意義與它對預算估計的影響。</summary>
    public string OutputLimitHelp { get; } = AiStrings.Get("Model.MaxOutputTokens.Help");

    public string UseSuggestedOutputLabel { get; } = AiStrings.Format("Model.UseSuggestedOutput", AiText.Tokens(SuggestedOutputTokens));

    public string CapabilitiesLabel { get; } = AiStrings.Get("Model.Capabilities");

    public string StreamingLabel { get; } = AiText.Capability(AiModelCapabilities.Streaming);

    public string StructuredOutputLabel { get; } = AiText.Capability(AiModelCapabilities.StructuredOutput);

    public string ToolUseLabel { get; } = AiText.Capability(AiModelCapabilities.ToolUse);

    public string UsageReportingLabel { get; } = AiText.Capability(AiModelCapabilities.UsageReporting);

    public string TokenLimitFieldLabel { get; } = AiStrings.Get("Model.TokenLimitField");

    public string SupportsEffortLabel { get; } = AiStrings.Get("Model.SupportsEffort");

    public string RefusalFallbackLabel { get; } = AiStrings.Get("Model.RefusalFallback");

    public string PricesLabel { get; } = AiStrings.Get("Model.Prices");

    public string PricesHelp { get; } = AiStrings.Get("Model.Prices.Help");

    public string InputPriceLabel { get; } = AiStrings.Get("Model.InputPrice");

    public string OutputPriceLabel { get; } = AiStrings.Get("Model.OutputPrice");

    public string TestLabel { get; } = AiStrings.Get("Model.Test");

    /// <summary>連線測試送出什麼、計入預算。</summary>
    public string TestNote { get; } = AiStrings.Get("Model.Test.Note");

    public string ModelId
    {
        get => _modelId;
        set => Edit(ref _modelId, value ?? string.Empty);
    }

    public string? ModelIdError => _modelId.Trim().Length == 0 || _modelId.Any(char.IsControl) ? AiStrings.Get("Model.ModelIdRequired") : null;

    /// <summary>顯示的名稱；空白時使用模型識別碼。</summary>
    public string DisplayName
    {
        get => _displayName;
        set => Edit(ref _displayName, value ?? string.Empty);
    }

    public string ContextWindowText
    {
        get => _contextWindowText;
        set => Edit(ref _contextWindowText, value ?? string.Empty);
    }

    public string? ContextWindowError => ParseCount(_contextWindowText) is null ? AiStrings.Get("Model.CountInvalid") : null;

    /// <summary>每次呼叫的輸出上限。</summary>
    public string MaxOutputTokensText
    {
        get => _maxOutputTokensText;
        set
        {
            Edit(ref _maxOutputTokensText, value ?? string.Empty);
            UseSuggestedOutputCommand?.NotifyCanExecuteChanged();
        }
    }

    public string? MaxOutputTokensError => ParseCount(_maxOutputTokensText) is not { } output
        ? AiStrings.Get("Model.CountInvalid")
        : ParseCount(_contextWindowText) is { } context && output > context ? AiStrings.Get("Model.OutputExceedsContext") : null;

    /// <summary>
    /// 以目前的輸出上限說明送出前的預算估計：每次呼叫以「估計的輸入 + 這個上限」檢查預算；單價已知時另說明輸出部分的費用上限。
    /// 上限無法解析時為 <see langword="null"/>。
    /// </summary>
    public string? OutputEstimateText
    {
        get
        {
            if (ParseCount(_maxOutputTokensText) is not { } output)
            {
                return null;
            }

            string text = AiStrings.Format("Model.OutputEstimate", AiText.Tokens(output));
            if (ParsePrice(_outputPriceText, out decimal? price) && price is { } perMillion)
            {
                text = AiStrings.Format("Model.OutputEstimate.Cost", text, AiText.Cost(output * perMillion / 1_000_000m));
            }

            return text;
        }
    }

    /// <summary>輸出上限高於 <see cref="HighOutputTokens"/>：預算的估計會偏大，接近上限時任務容易被判為預算不足。</summary>
    public bool ShowsHighOutputNotice => ParseCount(_maxOutputTokensText) > HighOutputTokens;

    /// <summary>輸出上限偏高的說明；不偏高時為 <see langword="null"/>。</summary>
    public string? HighOutputNotice => ShowsHighOutputNotice ? AiStrings.Format("Model.HighOutput", AiText.Tokens(SuggestedOutputTokens)) : null;

    public bool Streaming
    {
        get => _streaming;
        set => Edit(ref _streaming, value);
    }

    public bool StructuredOutput
    {
        get => _structuredOutput;
        set => Edit(ref _structuredOutput, value);
    }

    public bool ToolUse
    {
        get => _toolUse;
        set => Edit(ref _toolUse, value);
    }

    public bool UsageReporting
    {
        get => _usageReporting;
        set => Edit(ref _usageReporting, value);
    }

    /// <summary>OpenAI 相容端點的輸出上限欄位。</summary>
    public IReadOnlyList<AiOption<AiTokenLimitField>> TokenLimitFields { get; }

    public AiOption<AiTokenLimitField> TokenLimitField
    {
        get => _tokenLimitField;
        set
        {
            if (value is not null)
            {
                Edit(ref _tokenLimitField, value);
            }
        }
    }

    public bool SupportsEffort
    {
        get => _supportsEffort;
        set => Edit(ref _supportsEffort, value);
    }

    public bool RefusalFallback
    {
        get => _refusalFallback;
        set => Edit(ref _refusalFallback, value);
    }

    /// <summary>輸入的單價（美元，每百萬 token）；空白表示未知。</summary>
    public string InputPriceText
    {
        get => _inputPriceText;
        set => Edit(ref _inputPriceText, value ?? string.Empty);
    }

    /// <summary>輸出的單價（美元，每百萬 token）；空白表示未知。</summary>
    public string OutputPriceText
    {
        get => _outputPriceText;
        set => Edit(ref _outputPriceText, value ?? string.Empty);
    }

    /// <summary>單價的問題：不是非負的數字，或只填了其中一個。</summary>
    public string? PriceError
    {
        get
        {
            if (!ParsePrice(_inputPriceText, out decimal? input) || !ParsePrice(_outputPriceText, out decimal? output))
            {
                return AiStrings.Get("Model.PriceInvalid");
            }

            return (input is null) != (output is null) ? AiStrings.Get("Model.PriceBoth") : null;
        }
    }

    /// <summary>儲存被拒絕的原因；下一次修改時清除。</summary>
    public string? SaveError
    {
        get => _saveError;
        private set => SetProperty(ref _saveError, value);
    }

    /// <summary>有未儲存的變更（新增中的模型設定檔一律是）。</summary>
    public bool IsDirty => _alwaysDirty || BuildDraft() != _initial;

    /// <summary>內容可以儲存。</summary>
    public bool IsValid => BuildDraft() is not null;

    /// <summary>連線測試只對已儲存、沒有未儲存變更的設定檔執行（測試的是保存的內容）。</summary>
    public bool CanTest => !IsNew && !IsDirty && !_isTesting;

    public bool IsTesting
    {
        get => _isTesting;
        private set
        {
            if (SetProperty(ref _isTesting, value))
            {
                TestCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(CanTest));
            }
        }
    }

    /// <summary>連線測試的結果：成功時是延遲、回應的模型與是否回報用量；失敗時是原因。</summary>
    public string? TestResultText
    {
        get => _testResultText;
        private set => SetProperty(ref _testResultText, value);
    }

    /// <summary>連線測試成功（<see langword="null"/>：還沒有測試）。</summary>
    public bool? TestSucceeded
    {
        get => _testSucceeded;
        private set => SetProperty(ref _testSucceeded, value);
    }

    public IAsyncRelayCommand TestCommand { get; }

    public IRelayCommand UseSuggestedOutputCommand { get; }

    /// <summary>欄位組成的內容；任何欄位不合法時為 <see langword="null"/>。</summary>
    public AiModelProfileDraft? BuildDraft()
    {
        if (ModelIdError is not null || ContextWindowError is not null || MaxOutputTokensError is not null || PriceError is not null)
        {
            return null;
        }

        ParsePrice(_inputPriceText, out decimal? input);
        ParsePrice(_outputPriceText, out decimal? output);
        AiModelCapabilities capabilities =
            (_streaming ? AiModelCapabilities.Streaming : AiModelCapabilities.None)
            | (_structuredOutput ? AiModelCapabilities.StructuredOutput : AiModelCapabilities.None)
            | (_toolUse ? AiModelCapabilities.ToolUse : AiModelCapabilities.None)
            | (_usageReporting ? AiModelCapabilities.UsageReporting : AiModelCapabilities.None);
        return new AiModelProfileDraft(
            _provider.Id,
            _modelId.Trim(),
            string.IsNullOrWhiteSpace(_displayName) ? null : _displayName.Trim(),
            ParseCount(_contextWindowText)!.Value,
            ParseCount(_maxOutputTokensText)!.Value,
            capabilities,
            _tokenLimitField.Value,
            IsAnthropic && _supportsEffort,
            IsAnthropic && _refusalFallback,
            input,
            output);
    }

    /// <summary>保存：新增或修改模型設定檔。</summary>
    /// <returns>保存之後的模型設定檔。</returns>
    /// <exception cref="ArgumentException">內容不合法（例如供應者已不存在）。</exception>
    /// <exception cref="KeyNotFoundException">模型設定檔已被刪除。</exception>
    internal AiModelProfile Save()
    {
        AiModelProfileDraft draft = BuildDraft() ?? throw new ArgumentException("The model profile is not valid.");
        return _saved is { } saved ? _services.Settings.UpdateModel(saved.Id, draft) : _services.Settings.AddModel(draft);
    }

    /// <summary>保存被拒絕時就地說明。</summary>
    internal void ShowSaveError() => SaveError = AiStrings.Get("Model.Rejected");

    /// <summary>設定檔在別處改變：沒有未儲存的變更時以保存的值重新顯示，否則只更新版本。</summary>
    internal void SyncSaved(AiModelProfile profile)
    {
        bool dirty = IsDirty;
        _saved = profile;
        _initial = DraftOf(profile);
        if (!dirty)
        {
            Load(_initial);
        }

        OnPropertyChanged(string.Empty);
        TestCommand.NotifyCanExecuteChanged();
    }

    /// <summary>保存的模型設定檔對應的內容（用來比較有沒有變更）。</summary>
    internal static AiModelProfileDraft DraftOf(AiModelProfile profile) => new(
        profile.Provider,
        profile.ModelId,
        profile.DisplayName,
        profile.ContextWindow,
        profile.MaxOutputTokens,
        profile.Capabilities,
        profile.TokenLimitField,
        profile.SupportsEffort,
        profile.RefusalFallback,
        profile.InputPricePerMillion,
        profile.OutputPricePerMillion);

    private static int? ParseCount(string text) =>
        int.TryParse(text.Trim(), NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out int value) && value >= 1 ? value : null;

    /// <summary>空白是未知（成功、值為空）；其他文字必須是非負的數字。</summary>
    private static bool ParsePrice(string text, out decimal? price)
    {
        price = null;
        string trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return true;
        }

        if (decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.CurrentCulture, out decimal value) && value >= 0)
        {
            price = value;
            return true;
        }

        return false;
    }

    private static string Format(decimal? value) => value is { } number ? number.ToString(CultureInfo.CurrentCulture) : string.Empty;

    private void Load(AiModelProfileDraft draft)
    {
        _modelId = draft.ModelId;
        _displayName = draft.DisplayName ?? string.Empty;
        _contextWindowText = draft.ContextWindow.ToString(CultureInfo.CurrentCulture);
        _maxOutputTokensText = draft.MaxOutputTokens.ToString(CultureInfo.CurrentCulture);
        _streaming = draft.Capabilities.HasFlag(AiModelCapabilities.Streaming);
        _structuredOutput = draft.Capabilities.HasFlag(AiModelCapabilities.StructuredOutput);
        _toolUse = draft.Capabilities.HasFlag(AiModelCapabilities.ToolUse);
        _usageReporting = draft.Capabilities.HasFlag(AiModelCapabilities.UsageReporting);
        _tokenLimitField = TokenLimitFields.FirstOrDefault(option => option.Value == draft.TokenLimitField) ?? TokenLimitFields[0];
        _supportsEffort = draft.SupportsEffort;
        _refusalFallback = draft.RefusalFallback;
        _inputPriceText = Format(draft.InputPricePerMillion);
        _outputPriceText = Format(draft.OutputPricePerMillion);

        // 新增時的內容以欄位實際組成的值比較，顯示名稱的空白與模型識別碼的相同等細節才不會被當成變更
        _initial = BuildDraft() ?? draft;
    }

    private void Edit<T>(ref T field, T value)
    {
        if (!EqualityComparer<T>.Default.Equals(field, value))
        {
            field = value;
            SaveError = null;
            OnPropertyChanged(string.Empty);
            TestCommand?.NotifyCanExecuteChanged();
        }
    }

    private async Task TestAsync()
    {
        if (_saved is not { } saved)
        {
            return;
        }

        IsTesting = true;
        TestResultText = AiStrings.Get("Model.Test.Running");
        TestSucceeded = null;
        try
        {
            AiConnectionTestResult result = await _services.Gateway.TestConnectionAsync(saved.Id, CancellationToken.None);
            TestSucceeded = result.Succeeded;
            TestResultText = result.Succeeded
                ? AiStrings.Format(
                    "Model.Test.Succeeded",
                    result.Latency is { } latency ? AiText.Latency(latency) : AiStrings.Get("Model.Test.NotMeasured"),
                    result.ResponseModel ?? AiStrings.Get("Model.Test.NotReported"),
                    AiStrings.Get(result.UsageReported ? "Model.Test.UsageReported" : "Model.Test.UsageNotReported"))
                : AiStrings.Format("Model.Test.Failed", AiText.Failure(result.Failure ?? new AiFailure(AiFailureReason.InvalidResponse), _services.Time));
        }
#pragma warning disable CA1031 // 測試的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            TestSucceeded = false;
            TestResultText = AiStrings.Get("Model.Test.Error");
        }
        finally
        {
            IsTesting = false;
        }
    }
}
