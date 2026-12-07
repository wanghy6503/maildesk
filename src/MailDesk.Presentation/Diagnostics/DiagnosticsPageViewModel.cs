using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Diagnostics;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Diagnostics;

/// <summary>健康檢查結果清單中的一列。</summary>
/// <param name="Status">結果（決定圖示與顏色）。</param>
/// <param name="StatusText">結果的文字。</param>
/// <param name="Title">項目的標題。</param>
/// <param name="Description">說明。</param>
/// <param name="ActionLabel">動作按鈕的文字；沒有動作時為 <see langword="null"/>。</param>
/// <param name="ActionCommand">執行動作（切到設定中心的另一頁）；沒有動作時為 <see langword="null"/>。</param>
public sealed record HealthCheckRow(
    HealthStatus Status,
    string StatusText,
    string Title,
    string Description,
    string? ActionLabel,
    IRelayCommand? ActionCommand);

/// <summary>匯出前列出將包含的一項。</summary>
public sealed record DiagnosticsExportRow(string Text);

/// <summary>
/// 設定中心「資料與維護」的「診斷」頁：健康檢查（手動執行完整的檢查、結果清單與每個非正常項目的動作）、
/// 診斷匯出（匯出前列出將包含與不包含的內容，選擇位置後寫出 ZIP），以及詳細記錄的開關與剩餘時間。
/// </summary>
/// <remarks>
/// 開啟時顯示最近一次的結果（例如啟動後的背景檢查）；之後背景完成的檢查與詳細記錄的變更都會更新頁面。只能在介面執行緒上使用。
/// </remarks>
public sealed class DiagnosticsPageViewModel : ObservableObject, ISettingsCenterPage
{
    private static readonly TimeSpan RemainingRefresh = TimeSpan.FromMinutes(1);

    private readonly DiagnosticsPageServices _services;
    private readonly SettingsCenterPageContext _context;
    private IReadOnlyDictionary<AccountId, string> _accountNames = new Dictionary<AccountId, string>();
    private IReadOnlyList<HealthCheckRow> _rows = [];
    private string _lastCheckText = DiagnosticsStrings.Get("Health.NeverRun");
    private bool _isChecking;
    private string? _checkErrorText;
    private IReadOnlyList<DiagnosticsExportRow> _exportRows = [];
    private bool _isExporting;
    private string? _exportResultText;
    private string? _exportErrorText;
    private bool _isVerbose;
    private string _verboseStatusText = DiagnosticsStrings.Get("Verbose.Off");
    private string? _verboseErrorText;
    private ITimer? _remainingTimer;
    private bool _subscribed;
    private bool _disposed;

    public DiagnosticsPageViewModel(DiagnosticsPageServices services, SettingsCenterPageContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        _services = services;
        _context = context;
        RunCheckCommand = new AsyncRelayCommand(RunCheckAsync, () => !_isChecking);
        ExportCommand = new AsyncRelayCommand(ExportAsync, () => !_isExporting);
    }

    public string Id => DiagnosticsSettingsPages.PageId;

    public string Title { get; } = DiagnosticsStrings.Get("Page.Title");

    public string HealthTitle { get; } = DiagnosticsStrings.Get("Health.Title");

    public string HealthDescription { get; } = DiagnosticsStrings.Get("Health.Description");

    public string RunCheckLabel { get; } = DiagnosticsStrings.Get("Health.Run");

    public string ExportTitle { get; } = DiagnosticsStrings.Get("Export.Title");

    public string ExportDescription { get; } = DiagnosticsStrings.Get("Export.Description");

    public string ExportIncludedHeading { get; } = DiagnosticsStrings.Get("Export.Included");

    /// <summary>不包含的內容：機密與權杖、郵件的內容、主旨、位址、檔名、提示詞與模型的回應。</summary>
    public string ExportExcludedText { get; } = DiagnosticsStrings.Get("Export.Excluded");

    public string ExportLabel { get; } = DiagnosticsStrings.Get("Export.Button");

    public string VerboseTitle { get; } = DiagnosticsStrings.Get("Verbose.Title");

    public string VerboseDescription { get; } = DiagnosticsStrings.Get("Verbose.Description");

    public string VerboseToggleLabel { get; } = DiagnosticsStrings.Get("Verbose.Toggle");

    /// <summary>健康檢查的結果，依部分排列；還沒有結果時是空的。</summary>
    public IReadOnlyList<HealthCheckRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    /// <summary>最近一次檢查的時間與範圍，或「還沒有執行過」；檢查中時是「正在檢查…」。</summary>
    public string LastCheckText
    {
        get => _lastCheckText;
        private set => SetProperty(ref _lastCheckText, value);
    }

    public IAsyncRelayCommand RunCheckCommand { get; }

    public bool IsChecking
    {
        get => _isChecking;
        private set
        {
            if (SetProperty(ref _isChecking, value))
            {
                RunCheckCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>手動的檢查無法完成時的說明；沒有時為 <see langword="null"/>。</summary>
    public string? CheckErrorText
    {
        get => _checkErrorText;
        private set => SetProperty(ref _checkErrorText, value);
    }

    /// <summary>匯出將包含的項目；讀取之前是空的。</summary>
    public IReadOnlyList<DiagnosticsExportRow> ExportRows
    {
        get => _exportRows;
        private set => SetProperty(ref _exportRows, value);
    }

    public IAsyncRelayCommand ExportCommand { get; }

    public bool IsExporting
    {
        get => _isExporting;
        private set
        {
            if (SetProperty(ref _isExporting, value))
            {
                ExportCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(ExportProgressText));
            }
        }
    }

    /// <summary>匯出進行中的說明；沒有在匯出時為 <see langword="null"/>。</summary>
    public string? ExportProgressText => _isExporting ? DiagnosticsStrings.Get("Export.Running") : null;

    /// <summary>上一次匯出的結果；沒有時為 <see langword="null"/>。</summary>
    public string? ExportResultText
    {
        get => _exportResultText;
        private set => SetProperty(ref _exportResultText, value);
    }

    /// <summary>上一次匯出失敗的原因；沒有時為 <see langword="null"/>。</summary>
    public string? ExportErrorText
    {
        get => _exportErrorText;
        private set => SetProperty(ref _exportErrorText, value);
    }

    /// <summary>詳細記錄是否開啟（開關的繫結）：設為 <see langword="true"/> 開啟 30 分鐘，設為 <see langword="false"/> 立即關閉。</summary>
    public bool IsVerbose
    {
        get => _isVerbose;
        set
        {
            if (value == _isVerbose || _disposed)
            {
                return;
            }

            VerboseErrorText = null;
            try
            {
                if (value)
                {
                    _services.Verbose.Enable();
                }
                else
                {
                    _services.Verbose.Disable();
                }
            }
#pragma warning disable CA1031 // 設定檔無法保存時開關維持原狀並就地說明，不讓例外離開繫結
            catch (Exception exception)
#pragma warning restore CA1031
            {
                _services.ReportFailure?.Invoke(exception);
                VerboseErrorText = DiagnosticsStrings.Get("Verbose.Failed");
            }

            RefreshVerbose();
        }
    }

    /// <summary>「未開啟」或「還剩 N 分鐘（HH:mm 結束）」。</summary>
    public string VerboseStatusText
    {
        get => _verboseStatusText;
        private set => SetProperty(ref _verboseStatusText, value);
    }

    /// <summary>開關無法保存時的說明；沒有時為 <see langword="null"/>。</summary>
    public string? VerboseErrorText
    {
        get => _verboseErrorText;
        private set => SetProperty(ref _verboseErrorText, value);
    }

    /// <summary>顯示最近一次的結果、讀取帳號的名稱與匯出將包含的內容；失敗時就地說明，不以例外結束。</summary>
    public async Task LoadAsync()
    {
        if (!_subscribed)
        {
            _services.Health.Changed += OnHealthChanged;
            _services.Verbose.Changed += OnVerboseChanged;
            _subscribed = true;
        }

        RefreshVerbose();
        _remainingTimer ??= _services.Time.CreateTimer(_ => _services.Ui.Post(_ => RefreshVerbose(), null), null, RemainingRefresh, RemainingRefresh);

        await LoadAccountNamesAsync();
        ShowReport(_services.Health.Latest);
        await LoadExportPlanAsync();
    }

    /// <summary>執行完整的健康檢查（含資料庫的完整性檢查）並顯示結果。</summary>
    public async Task RunCheckAsync()
    {
        if (_isChecking || _disposed)
        {
            return;
        }

        IsChecking = true;
        CheckErrorText = null;
        LastCheckText = DiagnosticsStrings.Get("Health.Running");
        try
        {
            HealthCheckReport report = await _services.Health.RunAsync(HealthCheckDepth.Full, _context.Lifetime);
            if (!_disposed)
            {
                ShowReport(report);
            }
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 檢查的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            CheckErrorText = DiagnosticsStrings.Get("Health.Failed");
            ShowReport(_services.Health.Latest);
        }
        finally
        {
            IsChecking = false;
        }
    }

    /// <summary>選擇位置後寫出診斷的 ZIP 檔；取消選擇時不做任何事。失敗就地說明，不以例外結束。</summary>
    public async Task ExportAsync()
    {
        if (_isExporting || _disposed)
        {
            return;
        }

        string? destination = _services.Dialogs.ChooseExportDestination(_services.Export.SuggestFileName());
        if (destination is null || _isExporting || _disposed)
        {
            return;
        }

        ExportResultText = null;
        ExportErrorText = null;
        IsExporting = true;
        try
        {
            DiagnosticsExportResult result = await _services.Export.ExportAsync(destination, _context.Lifetime);
            ExportResultText = DiagnosticsStrings.Format("Export.Done", result.FilePath, DiagnosticsText.Size(result.FileBytes));
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ExportErrorText = DiagnosticsStrings.Get("Export.CannotWrite");
        }
#pragma warning disable CA1031 // 匯出的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            ExportErrorText = DiagnosticsStrings.Get("Export.Failed");
        }
        finally
        {
            IsExporting = false;
        }
    }

    /// <summary>檢查與匯出不需要詢問：離開頁面時它們在背景完成或隨設定中心關閉取消。</summary>
    public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _remainingTimer?.Dispose();
        if (_subscribed)
        {
            _services.Health.Changed -= OnHealthChanged;
            _services.Verbose.Changed -= OnVerboseChanged;
        }
    }

    private async Task LoadAccountNamesAsync()
    {
        if (_services.Accounts is not { } accounts)
        {
            return;
        }

        try
        {
            MailboxDirectory directory = await accounts.GetAsync(_context.Lifetime);
            _accountNames = directory.Accounts.ToDictionary(entry => entry.Account.Id, entry => entry.Account.Name);
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // 沒有名稱時帳號以識別碼顯示，不影響其他部分
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
        }
    }

    private async Task LoadExportPlanAsync()
    {
        try
        {
            DiagnosticsExportPlan plan = await _services.Export.PlanAsync(_context.Lifetime);
            if (!_disposed)
            {
                ExportRows = [.. plan.Parts.Select(part => new DiagnosticsExportRow(PartText(part, plan.LogFiles)))];
            }
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // 列不出內容時仍然可以匯出
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
        }
    }

    private static string PartText(DiagnosticsExportPart part, int logFiles) => part == DiagnosticsExportPart.Logs
        ? DiagnosticsStrings.Format("Export.Part.Logs", logFiles.ToString("N0", CultureInfo.CurrentCulture))
        : DiagnosticsStrings.Get("Export.Part." + part);

    private void ShowReport(HealthCheckReport? report)
    {
        if (report is null)
        {
            Rows = [];
            LastCheckText = DiagnosticsStrings.Get("Health.NeverRun");
            return;
        }

        Rows = [.. report.Items.Select(item => Row(item, report.Depth))];
        LastCheckText = DiagnosticsStrings.Format(
            report.Depth == HealthCheckDepth.Full ? "Health.Last.Full" : "Health.Last.Quick",
            DiagnosticsText.LocalTime(report.CompletedAt, _services.Time),
            DiagnosticsText.Status(report.Overall));
    }

    private HealthCheckRow Row(HealthCheckItem item, HealthCheckDepth depth)
    {
        HealthActionTarget? target = HealthActionTargets.For(item.Action);

        // 帳號的問題前往帳號頁時同時捲動到那個帳號
        string? itemId = target is { PageId: AccountsSettingsPage.PageId } && item.Account is { } account
            ? AccountsSettingsPage.ItemFor(account)
            : target?.ItemId;
        return new HealthCheckRow(
            item.Status,
            DiagnosticsText.Status(item.Status),
            DiagnosticsText.Title(item, _accountNames),
            DiagnosticsText.Description(item, depth, _services.Time),
            target is null ? null : DiagnosticsText.ActionLabel(item.Action),
            target is null ? null : new RelayCommand(() => _context.ShowPage(target.PageId, itemId)));
    }

    private void RefreshVerbose()
    {
        if (_disposed)
        {
            return;
        }

        DateTimeOffset? until = _services.Verbose.ActiveUntil;
        DateTimeOffset now = _services.Time.GetUtcNow();
        if (until is { } end && end > now)
        {
            int minutes = (int)Math.Ceiling((end - now).TotalMinutes);
            VerboseStatusText = DiagnosticsStrings.Format(
                "Verbose.Remaining",
                minutes.ToString(CultureInfo.CurrentCulture),
                TimeZoneInfo.ConvertTime(end, _services.Time.LocalTimeZone).ToString("t", CultureInfo.CurrentCulture));
            SetVerbose(true);
        }
        else
        {
            VerboseStatusText = DiagnosticsStrings.Get("Verbose.Off");
            SetVerbose(false);
        }
    }

    private void SetVerbose(bool value)
    {
        if (_isVerbose != value)
        {
            _isVerbose = value;
            OnPropertyChanged(nameof(IsVerbose));
        }
    }

    /// <summary>背景完成的檢查可能在任何執行緒上通知，轉到介面執行緒再顯示；手動檢查中由它自己顯示。</summary>
    private void OnHealthChanged(object? sender, EventArgs e) => _services.Ui.Post(
        _ =>
        {
            if (!_disposed && !_isChecking)
            {
                ShowReport(_services.Health.Latest);
            }
        },
        null);

    private void OnVerboseChanged(object? sender, EventArgs e) => _services.Ui.Post(_ => RefreshVerbose(), null);
}
