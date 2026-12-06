using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Ai.Triage;

/// <summary>
/// 一個帳號的智慧整理：啟用（啟用前先確認會把什麼送到哪個端點）、每日的封數與費用上限，以及今天的狀態。
/// </summary>
public sealed class SmartTriageAccountRowViewModel : ObservableObject
{
    private readonly SmartTriagePageViewModel _page;
    private bool _enabled;
    private string _limitText;
    private string _costText;
    private string? _message;
    private string? _statusText;
    private string? _statusNote;
    private bool _syncing;

    internal SmartTriageAccountRowViewModel(SmartTriagePageViewModel page, Account account, SmartTriageAccountSettings settings)
    {
        _page = page;
        Account = account.Id;
        Name = SmartTriageStrings.Format("Account.Name", account.Name, account.Address);
        EnabledName = SmartTriageStrings.Format("Account.EnabledName", account.Name);
        _enabled = settings.Enabled;
        _limitText = settings.DailyMessageLimit.ToString(CultureInfo.CurrentCulture);
        _costText = settings.DailyCostLimit?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
        SaveLimitsCommand = new RelayCommand(() => _page.SaveLimits(this), () => BuildLimits() is not null);
    }

    public AccountId Account { get; }

    /// <summary>帳號的名稱與位址。</summary>
    public string Name { get; }

    /// <summary>開關的輔助名稱。</summary>
    public string EnabledName { get; }

    public string EnabledLabel { get; } = SmartTriageStrings.Get("Account.Enabled");

    public string LimitLabel { get; } = SmartTriageStrings.Get("Account.DailyLimit");

    public string CostLabel { get; } = SmartTriageStrings.Get("Account.DailyCost");

    public string SaveLimitsLabel { get; } = SmartTriageStrings.Get("Account.SaveLimits");

    /// <summary>啟用；開啟時先由頁面確認（取消時回到關閉），關閉時立即保存。</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (SetProperty(ref _enabled, value) && !_syncing)
            {
                _page.Toggle(this, value);
            }
        }
    }

    /// <summary>每日封數上限的文字（至少 1）。</summary>
    public string LimitText
    {
        get => _limitText;
        set
        {
            if (SetProperty(ref _limitText, value ?? string.Empty))
            {
                LimitsChanged();
            }
        }
    }

    /// <summary>每日費用上限的文字（美元）；空白表示沒有上限。</summary>
    public string CostText
    {
        get => _costText;
        set
        {
            if (SetProperty(ref _costText, value ?? string.Empty))
            {
                LimitsChanged();
            }
        }
    }

    public string? LimitError => ParseLimit(_limitText, out _) ? null : SmartTriageStrings.Get("Account.LimitInvalid");

    public string? CostError => ParseCost(_costText, out _) ? null : SmartTriageStrings.Get("Account.CostInvalid");

    /// <summary>這一列的動作結果或失敗。</summary>
    public string? Message
    {
        get => _message;
        internal set => SetProperty(ref _message, value);
    }

    /// <summary>今天的用量；今天還沒有處理任何郵件時說明。</summary>
    public string? StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>今天停止處理的原因、沒有處理的原因或失敗的封數；沒有時為 <see langword="null"/>。</summary>
    public string? StatusNote
    {
        get => _statusNote;
        private set => SetProperty(ref _statusNote, value);
    }

    public IRelayCommand SaveLimitsCommand { get; }

    /// <summary>以保存的設定顯示（不觸發保存）。</summary>
    internal void Show(SmartTriageAccountSettings settings)
    {
        _syncing = true;
        try
        {
            Enabled = settings.Enabled;
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>今天的狀態。</summary>
    internal void ShowToday(SmartTriageDay? day)
    {
        if (day is null || (day.Messages == 0 && day.Stopped is null && day.Failed == 0 && day.Blocked is null))
        {
            StatusText = SmartTriageStrings.Get("Account.Today.None");
            StatusNote = null;
            return;
        }

        string cost = day.MessagesWithUnknownCost == 0 ? AiText.Cost(day.CostUsd)
            : day.MessagesWithUnknownCost >= day.Messages ? AiStrings.Get("CostUnknown")
            : AiStrings.Format("CostAtLeast", AiText.Cost(day.CostUsd), day.MessagesWithUnknownCost);
        StatusText = SmartTriageStrings.Format("Account.Today", day.Messages, cost);
        var notes = new List<string>();
        if (day.Stopped is { } stopped)
        {
            notes.Add(SmartTriageStrings.Get("Account.Stopped." + stopped));
        }

        if (day.Blocked is { } blocked)
        {
            notes.Add(SmartTriageStrings.Get("Account.Blocked." + blocked));
        }

        if (day.Failed > 0)
        {
            notes.Add(SmartTriageStrings.Format("Account.FailedCount", day.Failed));
        }

        StatusNote = notes.Count == 0 ? null : string.Join(" ", notes);
    }

    /// <summary>上限的欄位都合法時的設定；否則為 <see langword="null"/>。</summary>
    internal (int Limit, decimal? Cost)? BuildLimits() =>
        ParseLimit(_limitText, out int limit) && ParseCost(_costText, out decimal? cost) ? (limit, cost) : null;

    private static bool ParseLimit(string text, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out value) && value >= 1;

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

    private void LimitsChanged()
    {
        Message = null;
        OnPropertyChanged(nameof(LimitError));
        OnPropertyChanged(nameof(CostError));
        SaveLimitsCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>
/// AI 管理視窗的「智慧整理」分頁：說明智慧整理會把什麼送到哪個端點（遠端時明確提醒並建議本機模型）、逐帳號的啟用與每日上限，
/// 以及今天的用量與停止的原因。智慧整理預設關閉；啟用之前先確認，遠端的端點需要外傳的同意時在同一個確認中取得。
/// </summary>
/// <remarks>
/// 使用的模型是「功能與預算」中智慧整理的模型（沒有指定時是「大量與背景」模型，再沒有時是預設模型），這裡只說明並提供前往的按鈕。
/// 這個分頁不執行任何 AI。
/// </remarks>
public sealed class SmartTriagePageViewModel : AiSettingsPage
{
    private readonly ISmartTriageSettings _triage;
    private readonly ISmartTriageResults _results;
    private readonly IMailboxDirectory _directory;
    private string? _endpointText;
    private string? _endpointNote;
    private bool _isRemote;
    private bool _canEnable;

    /// <param name="services">AI 設定的服務（設定、閘道的端點描述、時間與介面執行緒）。</param>
    /// <param name="context">分頁的環境。</param>
    /// <param name="triage">智慧整理的逐帳號設定。</param>
    /// <param name="results">今天的狀態。</param>
    /// <param name="directory">帳號。</param>
    public SmartTriagePageViewModel(
        AiSettingsServices services,
        AiSettingsPageContext context,
        ISmartTriageSettings triage,
        ISmartTriageResults results,
        IMailboxDirectory directory)
        : base(services, context)
    {
        ArgumentNullException.ThrowIfNull(triage);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(directory);
        _triage = triage;
        _results = results;
        _directory = directory;
        OpenFeaturesCommand = new RelayCommand(() => Context.ShowPage(AiSettingsPageIds.Features));
        RefreshStatusCommand = new AsyncRelayCommand(RefreshStatusAsync);
        _triage.Changed += OnTriageChanged;
    }

    public override string Id => AiSettingsPageIds.SmartTriage;

    public override string Title { get; } = SmartTriageStrings.Get("Page.Title");

    public string Description { get; } = SmartTriageStrings.Get("Page.Description");

    public string EndpointHeading { get; } = SmartTriageStrings.Get("Endpoint.Heading");

    /// <summary>送出的內容。</summary>
    public string ContentText { get; } = SmartTriageStrings.Format("Endpoint.Content", AiText.Content(AiOutboundContent.MessageText));

    public string ModelHint { get; } = SmartTriageStrings.Get("Endpoint.ModelHint");

    public string OpenFeaturesLabel { get; } = SmartTriageStrings.Get("Endpoint.OpenFeatures");

    public string AccountsHeading { get; } = SmartTriageStrings.Get("Accounts.Heading");

    public string RefreshStatusLabel { get; } = SmartTriageStrings.Get("Accounts.Refresh");

    /// <summary>智慧整理使用的模型與端點；AI 尚未設定時說明。</summary>
    public string? EndpointText
    {
        get => _endpointText;
        private set => SetProperty(ref _endpointText, value);
    }

    /// <summary>端點的提醒：遠端時說明郵件會送到哪裡並建議本機模型，本機時說明不會離開這台電腦，「每次送出前確認」時說明無法在背景執行。</summary>
    public string? EndpointNote
    {
        get => _endpointNote;
        private set => SetProperty(ref _endpointNote, value);
    }

    /// <summary>端點是遠端：提醒以警示呈現。</summary>
    public bool IsRemote
    {
        get => _isRemote;
        private set => SetProperty(ref _isRemote, value);
    }

    /// <summary>可以啟用：AI 已設定，而且供應者沒有設「每次送出前確認」。</summary>
    public bool CanEnable
    {
        get => _canEnable;
        private set => SetProperty(ref _canEnable, value);
    }

    public ObservableCollection<SmartTriageAccountRowViewModel> Accounts { get; } = [];

    /// <summary>沒有任何帳號時的說明。</summary>
    public string? AccountsEmptyText => Accounts.Count == 0 ? SmartTriageStrings.Get("Accounts.Empty") : null;

    public IRelayCommand OpenFeaturesCommand { get; }

    public IAsyncRelayCommand RefreshStatusCommand { get; }

    /// <summary>最近一次啟用的流程（確認與保存）；供呼叫端等待。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    public override async Task LoadAsync()
    {
        Refresh(Current);
        try
        {
            MailboxDirectory directory = await _directory.GetAsync(Context.Lifetime);
            Accounts.Clear();
            foreach (AccountFolders entry in directory.Accounts)
            {
                Accounts.Add(new SmartTriageAccountRowViewModel(this, entry.Account, _triage.ForAccount(entry.Account.Id)));
            }

            OnPropertyChanged(nameof(AccountsEmptyText));
            await RefreshStatusAsync();
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉中
        }
#pragma warning disable CA1031 // 帳號的讀取失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
        }
    }

    /// <summary>重新讀取每個帳號今天的狀態。</summary>
    public async Task RefreshStatusAsync()
    {
        if (IsDisposed)
        {
            return;
        }

        try
        {
            IReadOnlyList<SmartTriageDay> today = await _results.GetTodayAsync(Context.Lifetime);
            foreach (SmartTriageAccountRowViewModel row in Accounts)
            {
                row.ShowToday(today.FirstOrDefault(day => day.Account == row.Account));
            }
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉中
        }
#pragma warning disable CA1031 // 狀態的讀取失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
        }
    }

    protected override void Refresh(AiSettings settings)
    {
        AiEndpointDescription? endpoint = Services.Gateway.DescribeEndpoint(AiAction.SmartTriage);
        IsRemote = endpoint is { IsLocal: false };
        CanEnable = endpoint is not null && endpoint.Consent != AiConsentState.EachSend;
        if (endpoint is null)
        {
            EndpointText = SmartTriageStrings.Get("Endpoint.NotConfigured");
            EndpointNote = null;
            return;
        }

        EndpointText = SmartTriageStrings.Format("Endpoint.Text", endpoint.ModelDisplayName, endpoint.Host, AiText.Location(endpoint.IsLocal));
        EndpointNote = endpoint.Consent == AiConsentState.EachSend ? SmartTriageStrings.Get("Endpoint.EachSend")
            : endpoint.IsLocal ? SmartTriageStrings.Get("Endpoint.Local")
            : SmartTriageStrings.Format("Endpoint.Remote", endpoint.Host);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _triage.Changed -= OnTriageChanged;
        }

        base.Dispose(disposing);
    }

    /// <summary>開關改變：關閉時立即保存；開啟時先確認，取消或不能啟用時回到關閉。</summary>
    internal void Toggle(SmartTriageAccountRowViewModel row, bool enabled)
    {
        if (!enabled)
        {
            Save(row, settings => settings with { Enabled = false });
            return;
        }

        CurrentWork = EnableAsync(row);
    }

    internal void SaveLimits(SmartTriageAccountRowViewModel row)
    {
        if (row.BuildLimits() is not { } limits)
        {
            return;
        }

        if (Save(row, settings => settings with { DailyMessageLimit = limits.Limit, DailyCostLimit = limits.Cost }))
        {
            row.Message = SmartTriageStrings.Get("Account.Saved");
        }
    }

    private async Task EnableAsync(SmartTriageAccountRowViewModel row)
    {
        AiEndpointDescription? endpoint = Services.Gateway.DescribeEndpoint(AiAction.SmartTriage);
        if (endpoint is null || endpoint.Consent == AiConsentState.EachSend)
        {
            row.Message = SmartTriageStrings.Get(endpoint is null ? "Enable.NotConfigured" : "Enable.EachSend");
            row.Show(_triage.ForAccount(row.Account));
            return;
        }

        string message = endpoint.IsLocal
            ? SmartTriageStrings.Format("Enable.Confirm.Local", row.Name, endpoint.Host, endpoint.ModelDisplayName)
            : SmartTriageStrings.Format("Enable.Confirm.Remote", row.Name, endpoint.Host, endpoint.ModelDisplayName, AiText.Content(AiOutboundContent.MessageText));
        bool confirmed = await ConfirmAsync(SmartTriageStrings.Get("Enable.Confirm.Title"), message, SmartTriageStrings.Get("Enable.Confirm.Primary"), destructive: false);
        if (!confirmed || IsDisposed)
        {
            row.Show(_triage.ForAccount(row.Account));
            return;
        }

        // 確認的內容與外傳的同意相同（主機、模型、內容與「郵件內容會送到這個服務」）：背景的處理不會再跳出詢問
        if (endpoint.Consent == AiConsentState.Required)
        {
            try
            {
                Services.Settings.GrantConsent(endpoint.Provider);
            }
#pragma warning disable CA1031 // 同意的寫入失敗不得讓應用程式結束；不啟用，記錄並就地說明
            catch (Exception exception)
#pragma warning restore CA1031
            {
                Services.ReportFailure?.Invoke(exception);
                row.Message = SmartTriageStrings.Get("Account.Failed");
                row.Show(_triage.ForAccount(row.Account));
                return;
            }
        }

        Save(row, settings => settings with { Enabled = true });
    }

    private bool Save(SmartTriageAccountRowViewModel row, Func<SmartTriageAccountSettings, SmartTriageAccountSettings> change)
    {
        row.Message = null;
        try
        {
            _triage.Save(change(_triage.ForAccount(row.Account)));
            return true;
        }
#pragma warning disable CA1031 // 設定的寫入失敗不得讓應用程式結束；設定維持原狀，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Services.ReportFailure?.Invoke(exception);
            row.Message = SmartTriageStrings.Get("Account.Failed");
            row.Show(_triage.ForAccount(row.Account));
            return false;
        }
    }

    private void OnTriageChanged(object? sender, EventArgs e) => Services.Ui.Post(
        _ =>
        {
            if (IsDisposed)
            {
                return;
            }

            foreach (SmartTriageAccountRowViewModel row in Accounts)
            {
                row.Show(_triage.ForAccount(row.Account));
            }
        },
        null);
}
