using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Ai;

/// <summary>一種動作的模型與推理強度；選擇改變時立即寫入設定。</summary>
public sealed class AiActionRowViewModel : ObservableObject
{
    private readonly Action<AiActionRowViewModel> _changed;
    private AiOption<AiModelProfileId?> _model;
    private AiOption<AiEffort> _effort;
    private string? _effortNote;
    private bool _syncing;

    internal AiActionRowViewModel(AiAction action, AiOption<AiModelProfileId?> model, AiOption<AiEffort> effort, Action<AiActionRowViewModel> changed)
    {
        Action = action;
        Name = AiText.Action(action);
        _model = model;
        _effort = effort;
        _changed = changed;
    }

    public AiAction Action { get; }

    public string Name { get; }

    public string ModelName => AiStrings.Format("Features.Action.ModelName", Name);

    public string EffortName => AiStrings.Format("Features.Action.EffortName", Name);

    /// <summary>指定的模型；「使用預設模型」的值是 <see langword="null"/>。</summary>
    public AiOption<AiModelProfileId?> Model
    {
        get => _model;
        set
        {
            if (value is not null && SetProperty(ref _model, value) && !_syncing)
            {
                _changed(this);
            }
        }
    }

    public AiOption<AiEffort> Effort
    {
        get => _effort;
        set
        {
            if (value is not null && SetProperty(ref _effort, value) && !_syncing)
            {
                _changed(this);
            }
        }
    }

    /// <summary>實際使用的模型不接受推理強度時的說明；否則為 <see langword="null"/>。</summary>
    public string? EffortNote
    {
        get => _effortNote;
        private set => SetProperty(ref _effortNote, value);
    }

    internal void Show(AiOption<AiModelProfileId?> model, AiOption<AiEffort> effort, string? effortNote)
    {
        _syncing = true;
        try
        {
            Model = model;
            Effort = effort;
            EffortNote = effortNote;
        }
        finally
        {
            _syncing = false;
        }

        // 下拉選單在選項重建時可能清除了選取；再通知一次讓它選回來
        OnPropertyChanged(nameof(Model));
        OnPropertyChanged(nameof(Effort));
    }
}

/// <summary>「不再提示翻譯」的一種語言。</summary>
public sealed class AiLanguageRowViewModel
{
    internal AiLanguageRowViewModel(string code, Action<string> remove)
    {
        Code = code;
        Text = NameOf(code);
        RemoveName = AiStrings.Format("Features.Languages.RemoveName", Text);
        RemoveCommand = new RelayCommand(() => remove(code));
    }

    public string Code { get; }

    /// <summary>語言的名稱（以它自己的語言）與代碼，例如「English (en)」。</summary>
    public string Text { get; }

    public string RemoveName { get; }

    public IRelayCommand RemoveCommand { get; }

    private static string NameOf(string code)
    {
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(code);
            return string.IsNullOrEmpty(culture.NativeName) || string.Equals(culture.NativeName, code, StringComparison.OrdinalIgnoreCase)
                ? code
                : AiStrings.Format("Features.Languages.Item", culture.NativeName, code);
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }
}

/// <summary>
/// 「功能與預算」分頁：預設模型、大量與背景模型、每個動作的模型與推理強度；每日與每月的費用與 token 上限與目前的用量；
/// 逐功能的開關（閱讀區的精簡卡片、翻譯的提示與「不再提示」的語言）；清除 AI 快取。
/// </summary>
/// <remarks>
/// 模型、推理強度與開關的選擇立即寫入；預算的四個欄位以「儲存預算」寫入（空白表示沒有上限）。
/// 費用未知時一律顯示「未知」：單價或用量未知的呼叫不會被當成零元。
/// </remarks>
public sealed class AiFeaturesPageViewModel : AiSettingsPage
{
    private AiOption<AiModelProfileId?> _defaultModel;
    private AiOption<AiModelProfileId?> _bulkModel;
    private string _dailyCostText = string.Empty;
    private string _monthlyCostText = string.Empty;
    private string _dailyTokenText = string.Empty;
    private string _monthlyTokenText = string.Empty;
    private AiBudgetSettings _savedBudget = AiBudgetSettings.None;
    private string? _budgetMessage;
    private bool _readingCard;
    private bool _translationPrompt;
    private string? _todayText;
    private string? _monthText;
    private string? _usageNote;
    private bool _isLoadingUsage;
    private bool _isClearingCache;
    private string? _cacheResultText;
    private bool _syncing;

    public AiFeaturesPageViewModel(AiSettingsServices services, AiSettingsPageContext context)
        : base(services, context)
    {
        EffortChoices = [.. Enum.GetValues<AiEffort>().Select(effort => new AiOption<AiEffort>(effort, AiText.Effort(effort)))];
        _defaultModel = NoDefault;
        _bulkModel = UseDefault;
        SaveBudgetCommand = new RelayCommand(SaveBudget, () => IsBudgetValid && IsBudgetDirty);
        RevertBudgetCommand = new RelayCommand(() => ShowBudget(_savedBudget), () => IsBudgetDirty);
        RefreshUsageCommand = new AsyncRelayCommand(RefreshUsageAsync, () => !_isLoadingUsage);
        ClearCacheCommand = new AsyncRelayCommand(ClearCacheAsync, () => !_isClearingCache);
        foreach (AiAction action in AiActions.All)
        {
            Actions.Add(new AiActionRowViewModel(action, UseDefault, Effort(AiActions.DefaultEffort(action)), OnActionChanged));
        }
    }

    public override string Id => AiSettingsPageIds.Features;

    public override string Title { get; } = AiStrings.Get("Page.Features");

    public string ModelsHeading { get; } = AiStrings.Get("Features.Models.Heading");

    public string DefaultModelLabel { get; } = AiStrings.Get("Features.DefaultModel");

    public string BulkModelLabel { get; } = AiStrings.Get("Features.BulkModel");

    public string BulkModelDescription { get; } = AiStrings.Get("Features.BulkModel.Description");

    public string ActionsHeading { get; } = AiStrings.Get("Features.Actions.Heading");

    public string ActionsDescription { get; } = AiStrings.Get("Features.Actions.Description");

    public string ActionColumn { get; } = AiStrings.Get("Features.Actions.Action");

    public string ModelColumn { get; } = AiStrings.Get("Features.Actions.Model");

    public string EffortColumn { get; } = AiStrings.Get("Features.Actions.Effort");

    public string BudgetHeading { get; } = AiStrings.Get("Features.Budget.Heading");

    public string BudgetDescription { get; } = AiStrings.Get("Features.Budget.Description");

    public string DailyCostLabel { get; } = AiStrings.Get("Features.Budget.DailyCost");

    public string MonthlyCostLabel { get; } = AiStrings.Get("Features.Budget.MonthlyCost");

    public string DailyTokenLabel { get; } = AiStrings.Get("Features.Budget.DailyTokens");

    public string MonthlyTokenLabel { get; } = AiStrings.Get("Features.Budget.MonthlyTokens");

    public string SaveBudgetLabel { get; } = AiStrings.Get("Features.Budget.Save");

    public string RevertBudgetLabel { get; } = AiStrings.Get("Command.Revert");

    public string UsageHeading { get; } = AiStrings.Get("Features.Usage.Heading");

    public string RefreshUsageLabel { get; } = AiStrings.Get("Features.Usage.Refresh");

    public string SwitchesHeading { get; } = AiStrings.Get("Features.Switches.Heading");

    public string ReadingCardLabel { get; } = AiStrings.Get("Features.ReadingCard");

    public string ReadingCardDescription { get; } = AiStrings.Get("Features.ReadingCard.Description");

    public string TranslationPromptLabel { get; } = AiStrings.Get("Features.TranslationPrompt");

    public string TranslationPromptDescription { get; } = AiStrings.Get("Features.TranslationPrompt.Description");

    public string LanguagesLabel { get; } = AiStrings.Get("Features.Languages");

    public string RemoveLanguageLabel { get; } = AiStrings.Get("Features.Languages.Remove");

    public string CacheHeading { get; } = AiStrings.Get("Features.Cache.Heading");

    public string CacheDescription { get; } = AiStrings.Get("Features.Cache.Description");

    public string ClearCacheLabel { get; } = AiStrings.Get("Features.Cache.Clear");

    /// <summary>預設模型的選項：「未選擇」與每個模型設定檔。</summary>
    public ObservableCollection<AiOption<AiModelProfileId?>> DefaultModelChoices { get; } = [];

    /// <summary>動作與大量模型的選項：「使用預設模型」與每個模型設定檔。</summary>
    public ObservableCollection<AiOption<AiModelProfileId?>> ModelChoices { get; } = [];

    public IReadOnlyList<AiOption<AiEffort>> EffortChoices { get; }

    /// <summary>預設模型；改選時立即寫入。選「未選擇」時 AI 視為尚未設定。</summary>
    public AiOption<AiModelProfileId?> DefaultModel
    {
        get => _defaultModel;
        set
        {
            if (value is not null && SetProperty(ref _defaultModel, value) && !_syncing)
            {
                Run(() => Services.Settings.SetDefaultModel(value.Value));
            }
        }
    }

    /// <summary>沒有預設模型時的說明（AI 視為尚未設定）；否則為 <see langword="null"/>。</summary>
    public string? DefaultModelNote => Current.IsConfigured
        ? null
        : AiStrings.Get(Current.Models.Count == 0 ? "Features.DefaultModel.NoModels" : "Features.DefaultModel.None");

    /// <summary>智慧整理使用的「大量與背景」模型；改選時立即寫入。</summary>
    public AiOption<AiModelProfileId?> BulkModel
    {
        get => _bulkModel;
        set
        {
            if (value is not null && SetProperty(ref _bulkModel, value) && !_syncing)
            {
                Run(() => Services.Settings.SetBulkModel(value.Value));
            }
        }
    }

    /// <summary>每種動作的模型與推理強度。</summary>
    public ObservableCollection<AiActionRowViewModel> Actions { get; } = [];

    /// <summary>每日的費用上限（美元）；空白表示沒有上限。</summary>
    public string DailyCostText
    {
        get => _dailyCostText;
        set => EditBudget(ref _dailyCostText, value);
    }

    public string MonthlyCostText
    {
        get => _monthlyCostText;
        set => EditBudget(ref _monthlyCostText, value);
    }

    public string DailyTokenText
    {
        get => _dailyTokenText;
        set => EditBudget(ref _dailyTokenText, value);
    }

    public string MonthlyTokenText
    {
        get => _monthlyTokenText;
        set => EditBudget(ref _monthlyTokenText, value);
    }

    public string? DailyCostError => ParseCost(_dailyCostText, out _) ? null : AiStrings.Get("Features.Budget.CostInvalid");

    public string? MonthlyCostError => ParseCost(_monthlyCostText, out _) ? null : AiStrings.Get("Features.Budget.CostInvalid");

    public string? DailyTokenError => ParseTokens(_dailyTokenText, out _) ? null : AiStrings.Get("Features.Budget.TokensInvalid");

    public string? MonthlyTokenError => ParseTokens(_monthlyTokenText, out _) ? null : AiStrings.Get("Features.Budget.TokensInvalid");

    public bool IsBudgetValid => BuildBudget() is not null;

    public bool IsBudgetDirty => BuildBudget() is not { } budget || budget != _savedBudget;

    /// <summary>預算的保存結果或失敗。</summary>
    public string? BudgetMessage
    {
        get => _budgetMessage;
        private set => SetProperty(ref _budgetMessage, value);
    }

    /// <summary>今天的用量：呼叫數、token 與費用（費用未知時是「未知」），以及今天的上限。</summary>
    public string? TodayText
    {
        get => _todayText;
        private set => SetProperty(ref _todayText, value);
    }

    /// <summary>本月的用量與上限。</summary>
    public string? MonthText
    {
        get => _monthText;
        private set => SetProperty(ref _monthText, value);
    }

    /// <summary>費用不完整（有單價或用量未知的呼叫）時的說明，或讀取失敗的原因；否則為 <see langword="null"/>。</summary>
    public string? UsageNote
    {
        get => _usageNote;
        private set => SetProperty(ref _usageNote, value);
    }

    /// <summary>閱讀區的精簡卡片；改變時立即寫入。</summary>
    public bool ReadingCard
    {
        get => _readingCard;
        set
        {
            if (SetProperty(ref _readingCard, value) && !_syncing)
            {
                Run(() => Services.Settings.SetFeatures(Current.Features with { ReadingCard = value }));
            }
        }
    }

    /// <summary>翻譯的提示；改變時立即寫入。</summary>
    public bool TranslationPrompt
    {
        get => _translationPrompt;
        set
        {
            if (SetProperty(ref _translationPrompt, value) && !_syncing)
            {
                Run(() => Services.Settings.SetFeatures(Current.Features with { TranslationPrompt = value }));
            }
        }
    }

    /// <summary>選了「不再提示」的語言；可以逐一移除。</summary>
    public ObservableCollection<AiLanguageRowViewModel> SuppressedLanguages { get; } = [];

    /// <summary>沒有「不再提示」的語言時的說明。</summary>
    public string? LanguagesEmptyText => SuppressedLanguages.Count == 0 ? AiStrings.Get("Features.Languages.Empty") : null;

    /// <summary>清除快取的結果或失敗。</summary>
    public string? CacheResultText
    {
        get => _cacheResultText;
        private set => SetProperty(ref _cacheResultText, value);
    }

    public IRelayCommand SaveBudgetCommand { get; }

    public IRelayCommand RevertBudgetCommand { get; }

    public IAsyncRelayCommand RefreshUsageCommand { get; }

    public IAsyncRelayCommand ClearCacheCommand { get; }

    private static AiOption<AiModelProfileId?> NoDefault => new(null, AiStrings.Get("Features.DefaultModel.Unset"));

    private static AiOption<AiModelProfileId?> UseDefault => new(null, AiStrings.Get("Features.UseDefault"));

    public override async Task LoadAsync()
    {
        Refresh(Current);
        await RefreshUsageAsync();
    }

    public override async Task<bool> ConfirmLeaveAsync()
    {
        if (!IsBudgetDirty || Context.Confirmations is null)
        {
            return true;
        }

        ConfirmationResult result = await Context.Confirmations.ConfirmAsync(
            new ConfirmationRequest(AiStrings.Get("Unsaved.Title"), AiStrings.Get("Features.Budget.Unsaved"), AiStrings.Get("Unsaved.Save"))
            {
                SecondaryText = AiStrings.Get("Unsaved.Discard"),
            });
        return result.Choice switch
        {
            ConfirmationChoice.Primary => SaveBudgetCore(),
            ConfirmationChoice.Secondary => true,
            _ => false,
        };
    }

    /// <summary>重新讀取今天與本月的用量。</summary>
    public async Task RefreshUsageAsync()
    {
        if (_isLoadingUsage || IsDisposed)
        {
            return;
        }

        _isLoadingUsage = true;
        RefreshUsageCommand.NotifyCanExecuteChanged();
        try
        {
            AiUsageOverview usage = await Services.Gateway.GetUsageAsync(Context.Lifetime);
            TodayText = AiStrings.Format("Features.Usage.Today", Period(usage.Today), Limits(usage.Budget.DailyCostLimit, usage.Budget.DailyTokenLimit));
            MonthText = AiStrings.Format("Features.Usage.Month", Period(usage.ThisMonth), Limits(usage.Budget.MonthlyCostLimit, usage.Budget.MonthlyTokenLimit));
            UsageNote = usage.Today.CallsWithUnknownCost > 0 || usage.ThisMonth.CallsWithUnknownCost > 0 ? AiStrings.Get("Features.Usage.UnknownCost") : null;
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉中
        }
#pragma warning disable CA1031 // 用量的讀取失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Services.ReportFailure?.Invoke(exception);
            UsageNote = AiStrings.Get("Features.Usage.Failed");
        }
        finally
        {
            _isLoadingUsage = false;
            RefreshUsageCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>清除全部的 AI 結果快取（先確認，預設按鈕是取消）；不影響設定、任務紀錄、用量與稽核。</summary>
    public async Task ClearCacheAsync()
    {
        if (_isClearingCache
            || !await ConfirmAsync(AiStrings.Get("Features.Cache.Confirm.Title"), AiStrings.Get("Features.Cache.Confirm.Message"), AiStrings.Get("Features.Cache.Confirm.Primary"), destructive: true))
        {
            return;
        }

        _isClearingCache = true;
        ClearCacheCommand.NotifyCanExecuteChanged();
        CacheResultText = null;
        try
        {
            int removed = await Services.Gateway.ClearCacheAsync(Context.Lifetime);
            CacheResultText = AiStrings.Format("Features.Cache.Cleared", removed);
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉中
        }
#pragma warning disable CA1031 // 清除的失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Services.ReportFailure?.Invoke(exception);
            CacheResultText = AiStrings.Get("Features.Cache.Failed");
        }
        finally
        {
            _isClearingCache = false;
            ClearCacheCommand.NotifyCanExecuteChanged();
        }
    }

    protected override void Refresh(AiSettings settings)
    {
        _syncing = true;
        try
        {
            List<AiOption<AiModelProfileId?>> profiles = [.. settings.Models.Select(model => new AiOption<AiModelProfileId?>(model.Id, ModelText(settings, model)))];
            Replace(DefaultModelChoices, [NoDefault, .. profiles]);
            Replace(ModelChoices, [UseDefault, .. profiles]);
            DefaultModel = DefaultModelChoices.FirstOrDefault(option => option.Value == settings.DefaultModel) ?? DefaultModelChoices[0];
            BulkModel = ModelChoices.FirstOrDefault(option => option.Value == settings.BulkModel) ?? ModelChoices[0];
            foreach (AiActionRowViewModel row in Actions)
            {
                AiActionSettings? configured = settings.Actions.FirstOrDefault(entry => entry.Action == row.Action);
                AiOption<AiModelProfileId?> model = ModelChoices.FirstOrDefault(option => option.Value == configured?.Model) ?? ModelChoices[0];
                AiModelProfile? effective = settings.ModelFor(row.Action);
                string? note = effective is { SupportsEffort: false } ? AiStrings.Get("Features.Actions.NoEffort") : null;
                row.Show(model, Effort(settings.EffortFor(row.Action)), note);
            }

            ReadingCard = settings.Features.ReadingCard;
            TranslationPrompt = settings.Features.TranslationPrompt;
            SuppressedLanguages.Clear();
            foreach (string language in settings.Features.SuppressedTranslationLanguages)
            {
                SuppressedLanguages.Add(new AiLanguageRowViewModel(language, RemoveLanguage));
            }

            if (settings.Budget != _savedBudget)
            {
                bool dirty = IsBudgetDirty;
                _savedBudget = settings.Budget;
                if (!dirty)
                {
                    ShowBudget(settings.Budget);
                }
            }
        }
        finally
        {
            _syncing = false;
        }

        // 下拉選單在選項重建時可能清除了選取；再通知一次讓它選回來
        OnPropertyChanged(nameof(DefaultModel));
        OnPropertyChanged(nameof(BulkModel));
        OnPropertyChanged(nameof(DefaultModelNote));
        OnPropertyChanged(nameof(LanguagesEmptyText));
        OnPropertyChanged(nameof(IsBudgetDirty));
        SaveBudgetCommand.NotifyCanExecuteChanged();
        RevertBudgetCommand.NotifyCanExecuteChanged();
    }

    /// <summary>空白是沒有上限；其他文字必須是非負的數字。</summary>
    private static bool ParseCost(string text, out decimal? value)
    {
        value = null;
        string trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return true;
        }

        if (decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.CurrentCulture, out decimal parsed) && parsed >= 0)
        {
            value = parsed;
            return true;
        }

        return false;
    }

    private static bool ParseTokens(string text, out long? value)
    {
        value = null;
        string trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return true;
        }

        if (long.TryParse(trimmed, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out long parsed) && parsed >= 0)
        {
            value = parsed;
            return true;
        }

        return false;
    }

    private static string Format(decimal? value) => value is { } number ? number.ToString(CultureInfo.CurrentCulture) : string.Empty;

    private static string Format(long? value) => value is { } number ? number.ToString(CultureInfo.CurrentCulture) : string.Empty;

    /// <summary>一段期間的用量：呼叫數、計入預算的 token 與費用。</summary>
    private static string Period(AiUsagePeriod period) =>
        AiStrings.Format("Features.Usage.Period", period.Calls, AiText.Tokens(period.Tokens), AiText.PeriodCost(period));

    /// <summary>上限的說明：費用與 token 上限，都沒有時是「沒有上限」。</summary>
    private static string Limits(decimal? cost, long? tokens) => (cost, tokens) switch
    {
        (null, null) => AiStrings.Get("Features.Usage.NoLimit"),
        ({ } c, null) => AiStrings.Format("Features.Usage.Limit", AiText.Cost(c)),
        (null, { } t) => AiStrings.Format("Features.Usage.Limit", AiStrings.Format("Features.Usage.TokenLimit", AiText.Tokens(t))),
        ({ } c, { } t) => AiStrings.Format("Features.Usage.Limit", AiStrings.Format("Features.Usage.BothLimits", AiText.Cost(c), AiStrings.Format("Features.Usage.TokenLimit", AiText.Tokens(t)))),
    };

    private static string ModelText(AiSettings settings, AiModelProfile model) =>
        settings.FindProvider(model.Provider) is { } provider
            ? AiStrings.Format("Features.ModelOption", model.DisplayName, provider.Name)
            : model.DisplayName;

    private static void Replace<T>(ObservableCollection<T> collection, IReadOnlyList<T> items)
    {
        if (collection.SequenceEqual(items))
        {
            return;
        }

        collection.Clear();
        foreach (T item in items)
        {
            collection.Add(item);
        }
    }

    private AiOption<AiEffort> Effort(AiEffort effort) => EffortChoices.First(option => option.Value == effort);

    private AiBudgetSettings? BuildBudget()
    {
        if (!ParseCost(_dailyCostText, out decimal? dailyCost) || !ParseCost(_monthlyCostText, out decimal? monthlyCost)
            || !ParseTokens(_dailyTokenText, out long? dailyTokens) || !ParseTokens(_monthlyTokenText, out long? monthlyTokens))
        {
            return null;
        }

        return new AiBudgetSettings
        {
            DailyCostLimit = dailyCost,
            MonthlyCostLimit = monthlyCost,
            DailyTokenLimit = dailyTokens,
            MonthlyTokenLimit = monthlyTokens,
        };
    }

    private void ShowBudget(AiBudgetSettings budget)
    {
        _dailyCostText = Format(budget.DailyCostLimit);
        _monthlyCostText = Format(budget.MonthlyCostLimit);
        _dailyTokenText = Format(budget.DailyTokenLimit);
        _monthlyTokenText = Format(budget.MonthlyTokenLimit);
        BudgetChanged();
    }

    private void EditBudget(ref string field, string? value)
    {
        if (SetProperty(ref field, value ?? string.Empty))
        {
            BudgetMessage = null;
            BudgetChanged();
        }
    }

    private void BudgetChanged()
    {
        OnPropertyChanged(nameof(DailyCostText));
        OnPropertyChanged(nameof(MonthlyCostText));
        OnPropertyChanged(nameof(DailyTokenText));
        OnPropertyChanged(nameof(MonthlyTokenText));
        OnPropertyChanged(nameof(DailyCostError));
        OnPropertyChanged(nameof(MonthlyCostError));
        OnPropertyChanged(nameof(DailyTokenError));
        OnPropertyChanged(nameof(MonthlyTokenError));
        OnPropertyChanged(nameof(IsBudgetValid));
        OnPropertyChanged(nameof(IsBudgetDirty));
        SaveBudgetCommand?.NotifyCanExecuteChanged();
        RevertBudgetCommand?.NotifyCanExecuteChanged();
    }

    private void SaveBudget() => SaveBudgetCore();

    private bool SaveBudgetCore()
    {
        if (BuildBudget() is not { } budget)
        {
            return false;
        }

        BudgetMessage = null;
        try
        {
            Services.Settings.SetBudget(budget);
            _savedBudget = budget;
            BudgetMessage = AiStrings.Get("Features.Budget.Saved");
            BudgetChanged();
            _ = RefreshUsageAsync();
            return true;
        }
#pragma warning disable CA1031 // 預算的保存失敗不得讓應用程式結束；設定維持原狀，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Services.ReportFailure?.Invoke(exception);
            BudgetMessage = AiStrings.Get("Features.Budget.Failed");
            return false;
        }
    }


    private void OnActionChanged(AiActionRowViewModel row) =>
        Run(() => Services.Settings.SetAction(row.Action, row.Model.Value, row.Effort.Value));

    private void RemoveLanguage(string code) =>
        Run(() => Services.Settings.SetFeatures(Current.Features with
        {
            SuppressedTranslationLanguages = [.. Current.Features.SuppressedTranslationLanguages.Where(language => !string.Equals(language, code, StringComparison.OrdinalIgnoreCase))],
        }));

}
