using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;

namespace MailDesk.Presentation.Rules;

/// <summary>
/// 一條規則的編輯器：名稱、是否啟用、比對方式、條件列、動作列與「符合後不再處理後續的規則」，以及模擬執行。
/// 每次修改都重新檢查：有問題時 <see cref="Problems"/> 列出原因（含它在第幾個條件或動作），規則不能儲存。
/// </summary>
/// <remarks>
/// 儲存由 <see cref="RulesViewModel"/> 進行；儲存時儲存端回報的問題（例如目的地在這段期間被刪除）以 <see cref="ShowProblems"/> 加入，
/// 下一次修改時清除。只能在介面執行緒上使用。
/// </remarks>
public sealed class RuleEditorViewModel : ObservableObject
{
    private readonly RuleAccountOption _account;
    private readonly bool _alwaysDirty;
    private RuleDefinition _baseline;
    private string _name;
    private bool _enabled;
    private RuleChoice<RuleMatchMode> _matchMode;
    private bool _stopProcessing;
    private RuleDisabledReason? _disabledReason;
    private IReadOnlyList<RuleValidationProblem> _storeProblems = [];
    private IReadOnlyList<string> _problems = [];
    private bool _isDirty;

    /// <param name="services">服務（模擬執行用）。</param>
    /// <param name="account">規則所屬的帳號：可用的動作、目的地與模擬執行的資料夾。</param>
    /// <param name="rule">編輯的規則；新增時為 <see langword="null"/>。</param>
    /// <param name="definition">初始的內容。</param>
    /// <param name="alwaysDirty">新增而內容來自其他規則（複製）時為是：沒有修改也算尚未儲存，離開前會詢問。</param>
    /// <param name="lifetime">管理視窗的生命週期。</param>
    internal RuleEditorViewModel(
        RulesServices services,
        RuleAccountOption account,
        MailRule? rule,
        RuleDefinition definition,
        bool alwaysDirty,
        CancellationToken lifetime)
    {
        _account = account;
        _alwaysDirty = alwaysDirty;
        _baseline = definition;
        Rule = rule?.Id;
        StoredModifiedAt = rule?.ModifiedAt;
        Account = account.Id;
        _disabledReason = rule?.DisabledReason;
        _name = definition.Name;
        _enabled = definition.Enabled;
        _stopProcessing = definition.StopProcessing;
        MatchModes = [.. new[] { RuleMatchMode.All, RuleMatchMode.Any }.Select(mode => new RuleChoice<RuleMatchMode>(mode, RuleText.MatchMode(mode)))];
        _matchMode = MatchModes.First(choice => choice.Value == definition.MatchMode);
        foreach (RuleCondition condition in definition.Conditions)
        {
            Conditions.Add(new RuleConditionRowViewModel(condition, ConditionsChanged));
        }

        foreach (RuleAction action in definition.Actions)
        {
            Actions.Add(new RuleActionRowViewModel(action, account, Changed));
        }

        Renumber();
        Simulation = new RuleSimulationViewModel(services, account.Folders, () => Definition, () => ConditionsValid, lifetime);
        AddConditionCommand = new RelayCommand(AddCondition);
        RemoveConditionCommand = new RelayCommand<RuleConditionRowViewModel>(RemoveCondition);
        AddActionCommand = new RelayCommand(AddAction);
        RemoveActionCommand = new RelayCommand<RuleActionRowViewModel>(RemoveAction);
        Refresh();
    }

    /// <summary>編輯的規則；新增時為 <see langword="null"/>。</summary>
    public RuleId? Rule { get; }

    /// <summary>規則所屬的帳號。</summary>
    public AccountId Account { get; }

    public bool IsNew => Rule is null;

    /// <summary>編輯器依據的儲存內容的修改時間；新增時為 <see langword="null"/>。規則在別處改變時以它判斷。</summary>
    internal DateTimeOffset? StoredModifiedAt { get; private set; }

    /// <summary>編輯器的標題：新增時是「新規則」，否則是儲存的名稱。</summary>
    public string Title => IsNew ? RuleStrings.Get("Editor.NewTitle") : _baseline.Name;

    public string NameLabel { get; } = RuleStrings.Get("Editor.Name");

    public string EnabledLabel { get; } = RuleStrings.Get("Editor.Enabled");

    public string MatchModeLabel { get; } = RuleStrings.Get("Editor.MatchMode");

    public string ConditionsLabel { get; } = RuleStrings.Get("Editor.Conditions");

    public string ActionsLabel { get; } = RuleStrings.Get("Editor.Actions");

    public string AddConditionLabel { get; } = RuleStrings.Get("Editor.AddCondition");

    public string AddActionLabel { get; } = RuleStrings.Get("Editor.AddAction");

    public string StopProcessingLabel { get; } = RuleStrings.Get("Editor.StopProcessing");

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
            {
                Changed();
            }
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetProperty(ref _enabled, value))
            {
                Changed();
            }
        }
    }

    public IReadOnlyList<RuleChoice<RuleMatchMode>> MatchModes { get; }

    public RuleChoice<RuleMatchMode> SelectedMatchMode
    {
        get => _matchMode;
        set
        {
            if (value is not null && SetProperty(ref _matchMode, value))
            {
                ConditionsChanged();
            }
        }
    }

    public ObservableCollection<RuleConditionRowViewModel> Conditions { get; } = [];

    public ObservableCollection<RuleActionRowViewModel> Actions { get; } = [];

    public bool StopProcessing
    {
        get => _stopProcessing;
        set
        {
            if (SetProperty(ref _stopProcessing, value))
            {
                Changed();
            }
        }
    }

    /// <summary>規則被自動停用時的原因說明；沒有自動停用時為 <see langword="null"/>。</summary>
    public string? DisabledReasonText => _disabledReason is { } reason ? RuleStrings.Format("Editor.DisabledBecause", RuleText.Reason(reason)) : null;

    public IRelayCommand AddConditionCommand { get; }

    public IRelayCommand<RuleConditionRowViewModel> RemoveConditionCommand { get; }

    public IRelayCommand AddActionCommand { get; }

    public IRelayCommand<RuleActionRowViewModel> RemoveActionCommand { get; }

    /// <summary>不能儲存的原因，依名稱、條件、動作的順序；沒有問題時是空的。</summary>
    public IReadOnlyList<string> Problems
    {
        get => _problems;
        private set
        {
            if (!_problems.SequenceEqual(value))
            {
                _problems = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsValid));
                OnPropertyChanged(nameof(CannotSaveText));
            }
        }
    }

    public bool IsValid => _problems.Count == 0;

    /// <summary>「還不能儲存：」加上每個原因一行；可以儲存時為 <see langword="null"/>。</summary>
    public string? CannotSaveText => IsValid ? null : RuleStrings.Get("Editor.CannotSave") + Environment.NewLine + string.Join(Environment.NewLine, _problems);

    /// <summary>有尚未儲存的變更（複製出來的新規則一律算有）。</summary>
    public bool IsDirty
    {
        get => _isDirty;
        private set => SetProperty(ref _isDirty, value);
    }

    /// <summary>目前的內容。</summary>
    public RuleDefinition Definition => new()
    {
        Name = _name,
        Enabled = _enabled,
        MatchMode = _matchMode.Value,
        Conditions = [.. Conditions.Select(row => row.Condition)],
        Actions = [.. Actions.Select(row => row.Action)],
        StopProcessing = _stopProcessing,
    };

    public RuleSimulationViewModel Simulation { get; }

    /// <summary>條件與比對方式沒有問題（模擬執行只需要它們）。</summary>
    internal bool ConditionsValid => Conditions.Count > 0 && Conditions.All(row => row.Error is null);

    /// <summary>新的條件：寄件者包含（值待輸入）。</summary>
    internal static RuleCondition NewCondition { get; } = new(RuleField.From, RuleComparison.Contains, string.Empty);

    /// <summary>新的規則的初始內容：名稱待輸入、一個空白的條件、一個標為已讀的動作。</summary>
    internal static RuleDefinition NewDefinition { get; } = new()
    {
        Name = string.Empty,
        Conditions = [NewCondition],
        Actions = [new RuleAction(RuleActionKind.MarkRead)],
    };

    /// <summary>儲存端拒絕了這次儲存：列出它回報的問題，直到下一次修改。</summary>
    internal void ShowProblems(IReadOnlyList<RuleValidationProblem> problems)
    {
        _storeProblems = problems;
        Refresh();
    }

    /// <summary>
    /// 規則在別處改變了啟用狀態（清單的開關、執行時的自動停用），而編輯器有未儲存的變更：
    /// 儲存的基準與編輯中的值都改為新的狀態，其他未儲存的變更保留。
    /// </summary>
    internal void SyncEnabled(MailRule stored)
    {
        _baseline = _baseline with { Enabled = stored.Enabled };
        StoredModifiedAt = stored.ModifiedAt;
        _disabledReason = stored.DisabledReason;
        OnPropertyChanged(nameof(DisabledReasonText));
        if (SetProperty(ref _enabled, stored.Enabled, nameof(Enabled)))
        {
            Refresh();
        }
    }

    private static bool Same(RuleDefinition left, RuleDefinition right) =>
        left.Name == right.Name
        && left.Enabled == right.Enabled
        && left.MatchMode == right.MatchMode
        && left.StopProcessing == right.StopProcessing
        && left.Conditions.SequenceEqual(right.Conditions)
        && left.Actions.SequenceEqual(right.Actions);

    private void AddCondition()
    {
        Conditions.Add(new RuleConditionRowViewModel(NewCondition, ConditionsChanged));
        Renumber();
        ConditionsChanged();
    }

    private void RemoveCondition(RuleConditionRowViewModel? row)
    {
        if (row is not null && Conditions.Remove(row))
        {
            Renumber();
            ConditionsChanged();
        }
    }

    private void AddAction()
    {
        // 新的動作是帳號可用的動作中還沒有用到的第一個，沒有時是第一個
        IReadOnlyList<RuleActionKind> kinds = _account.ActionKinds;
        RuleActionKind kind = kinds.FirstOrDefault(candidate => Actions.All(row => row.SelectedKind.Value != candidate), kinds[0]);
        Actions.Add(new RuleActionRowViewModel(new RuleAction(kind), _account, Changed));
        Renumber();
        Changed();
    }

    private void RemoveAction(RuleActionRowViewModel? row)
    {
        if (row is not null && Actions.Remove(row))
        {
            Renumber();
            Changed();
        }
    }

    private void Renumber()
    {
        for (int index = 0; index < Conditions.Count; index++)
        {
            Conditions[index].Position = index + 1;
        }

        for (int index = 0; index < Actions.Count; index++)
        {
            Actions[index].Position = index + 1;
        }
    }

    private void ConditionsChanged()
    {
        Simulation.Invalidate();
        Changed();
    }

    private void Changed()
    {
        _storeProblems = [];
        Refresh();
    }

    private void Refresh()
    {
        RuleDefinition definition = Definition;
        IEnumerable<RuleValidationProblem> problems = RuleValidator.Validate(definition)
            .Concat(Actions
                .Select((row, index) => (row.Problem, index))
                .Where(entry => entry.Problem is RuleValidationError.ActionNotSupported or RuleValidationError.DestinationMissing)
                .Select(entry => new RuleValidationProblem(entry.Problem!.Value, Action: entry.index)))
            .Concat(_storeProblems);
        Problems = [.. problems.Select(RuleText.Problem).Distinct()];
        IsDirty = _alwaysDirty || !Same(definition, _baseline);
    }
}
