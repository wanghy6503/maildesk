using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;

namespace MailDesk.Presentation.Ai.Access;

/// <summary>稽核紀錄的期間篩選。</summary>
public enum AiAuditPeriod
{
    /// <summary>全部（紀錄最多保留 30 天）。</summary>
    All,

    /// <summary>最近 24 小時。</summary>
    LastDay,

    /// <summary>最近 7 天。</summary>
    LastWeek,
}

/// <summary>稽核紀錄的一列；文字都已在地化，參數的摘要原樣顯示（不含郵件內容）。</summary>
public sealed class AiAuditEntryViewModel
{
    internal AiAuditEntryViewModel(AiAccessAuditEntry entry, TimeZoneInfo zone)
    {
        Id = entry.Id;
        Time = TimeZoneInfo.ConvertTime(entry.Time, zone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        Client = AiAuditPageViewModel.ClientText(entry.Client);
        Session = string.IsNullOrEmpty(entry.SessionId) ? string.Empty : AiAccessStrings.Format("Audit.Session", Shorten(entry.SessionId));
        Tool = AiAccessStrings.Format("Audit.Tool", entry.Tool, LevelText(entry.Level));
        Outcome = AiAccessStrings.Get("Audit.Outcome." + entry.Outcome);
        IsRefused = entry.Outcome is MailboxToolOutcome.Denied or MailboxToolOutcome.InvalidArguments or MailboxToolOutcome.Error;
        Items = entry.ItemCount.ToString(CultureInfo.CurrentCulture);
        Arguments = entry.Arguments;
        AutomationName = AiAccessStrings.Format("Audit.Entry.Name", Time, Client, entry.Tool, Outcome);
    }

    public long Id { get; }

    /// <summary>當地時間。</summary>
    public string Time { get; }

    public string Client { get; }

    /// <summary>工作階段的前幾碼（不可信的文字，只顯示）；沒有時是空字串。</summary>
    public string Session { get; }

    /// <summary>工具名稱與它需要的等級。</summary>
    public string Tool { get; }

    public string Outcome { get; }

    /// <summary>找不到或未授權、參數無效或錯誤；畫面以文字之外再加上警示色。</summary>
    public bool IsRefused { get; }

    public string Items { get; }

    public string Arguments { get; }

    public string AutomationName { get; }

    private static string LevelText(MailboxAccessLevel level) => AiAccessStrings.Get("Audit.Level." + level);

    private static string Shorten(string session) => session.Length <= 8 ? session : session[..8] + "…";
}

/// <summary>「稽核」分頁需要的服務。</summary>
/// <param name="Audit">稽核紀錄的讀取與清除。</param>
/// <param name="Time">現在時間（期間的篩選）與當地時區（顯示）。</param>
public sealed record AiAuditServices(IAiAccessAudit Audit, TimeProvider Time);

/// <summary>
/// AI 管理視窗的「稽核」分頁：依用戶端與期間篩選、由新到舊分頁讀取（「載入更多」）、清除（依篩選的用戶端，確認之後）。
/// 有新的紀錄時只提示，不打斷正在看的清單；「重新整理」才重新讀取。只能在介面執行緒上使用。
/// </summary>
public sealed class AiAuditPageViewModel : AiSettingsPage
{
    /// <summary>一頁的筆數。</summary>
    public const int PageSize = 100;

    private readonly AiAuditServices _audit;
    private AiOption<AiClientKind?> _client;
    private AiOption<AiAuditPeriod> _period;
    private AiAccessAuditQuery? _query;
    private bool _hasMore;
    private bool _hasNewEntries;
    private bool _isLoaded;

    public AiAuditPageViewModel(AiSettingsServices services, AiAuditServices audit, AiSettingsPageContext context)
        : base(services, context)
    {
        ArgumentNullException.ThrowIfNull(audit);
        _audit = audit;
        Clients =
        [
            new(null, AiAccessStrings.Get("Audit.Client.All")),
            new(AiClientKind.Assistant, ClientText(AiClientKind.Assistant)),
            new(AiClientKind.Mcp, ClientText(AiClientKind.Mcp)),
        ];
        Periods =
        [
            new(AiAuditPeriod.All, AiAccessStrings.Get("Audit.Period.All")),
            new(AiAuditPeriod.LastDay, AiAccessStrings.Get("Audit.Period.Day")),
            new(AiAuditPeriod.LastWeek, AiAccessStrings.Get("Audit.Period.Week")),
        ];
        _client = Clients[0];
        _period = Periods[0];
        RefreshCommand = new AsyncRelayCommand(ReloadAsync);
        LoadMoreCommand = new AsyncRelayCommand(LoadMoreAsync, () => _hasMore);
        ClearCommand = new AsyncRelayCommand(ClearAsync);
        _audit.Audit.Changed += OnAuditChanged;
    }

    public override string Id => AiSettingsPageIds.Audit;

    public override string Title => AiAccessStrings.Get("Audit.Title");

    public string Description { get; } = AiAccessStrings.Get("Audit.Description");

    public string ClientLabel { get; } = AiAccessStrings.Get("Audit.Client");

    public string PeriodLabel { get; } = AiAccessStrings.Get("Audit.Period");

    public string RefreshLabel { get; } = AiAccessStrings.Get("Audit.Refresh");

    public string LoadMoreLabel { get; } = AiAccessStrings.Get("Audit.LoadMore");

    public string ClearLabel { get; } = AiAccessStrings.Get("Audit.Clear");

    public string EntriesName { get; } = AiAccessStrings.Get("Audit.Entries.Name");

    public string TimeColumn { get; } = AiAccessStrings.Get("Audit.Column.Time");

    public string ClientColumn { get; } = AiAccessStrings.Get("Audit.Column.Client");

    public string ToolColumn { get; } = AiAccessStrings.Get("Audit.Column.Tool");

    public string OutcomeColumn { get; } = AiAccessStrings.Get("Audit.Column.Outcome");

    public string ItemsColumn { get; } = AiAccessStrings.Get("Audit.Column.Items");

    public string ArgumentsColumn { get; } = AiAccessStrings.Get("Audit.Column.Arguments");

    public IReadOnlyList<AiOption<AiClientKind?>> Clients { get; }

    public IReadOnlyList<AiOption<AiAuditPeriod>> Periods { get; }

    /// <summary>用戶端的篩選；改變時重新讀取。</summary>
    public AiOption<AiClientKind?> SelectedClient
    {
        get => _client;
        set
        {
            if (SetProperty(ref _client, value ?? Clients[0]))
            {
                _ = ReloadAsync();
            }
        }
    }

    /// <summary>期間的篩選；改變時重新讀取。</summary>
    public AiOption<AiAuditPeriod> SelectedPeriod
    {
        get => _period;
        set
        {
            if (SetProperty(ref _period, value ?? Periods[0]))
            {
                _ = ReloadAsync();
            }
        }
    }

    /// <summary>讀取到的紀錄，由新到舊。</summary>
    public ObservableCollection<AiAuditEntryViewModel> Entries { get; } = [];

    /// <summary>還有更舊的紀錄。</summary>
    public bool HasMore
    {
        get => _hasMore;
        private set
        {
            if (SetProperty(ref _hasMore, value))
            {
                LoadMoreCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>讀取之後又有新的紀錄（或紀錄被清除）。</summary>
    public bool HasNewEntries
    {
        get => _hasNewEntries;
        private set => SetProperty(ref _hasNewEntries, value);
    }

    public string NewEntriesText { get; } = AiAccessStrings.Get("Audit.NewEntries");

    /// <summary>讀取完成且沒有符合的紀錄時的說明；其他時候為 <see langword="null"/>。</summary>
    public string? EmptyText => _isLoaded && Entries.Count == 0 ? AiAccessStrings.Get("Audit.Empty") : null;

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand LoadMoreCommand { get; }

    /// <summary>確認之後清除篩選的用戶端（全部時是所有用戶端）的紀錄。</summary>
    public IAsyncRelayCommand ClearCommand { get; }

    public override Task LoadAsync() => ReloadAsync();

    internal static string ClientText(AiClientKind client) =>
        AiAccessStrings.Get(client == AiClientKind.Mcp ? "Audit.Client.Mcp" : "Audit.Client.Assistant");

    protected override void Refresh(AiSettings settings)
    {
        // 稽核紀錄不在 AI 的設定中
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _audit.Audit.Changed -= OnAuditChanged;
        }

        base.Dispose(disposing);
    }

    /// <summary>以目前的篩選從最新的紀錄重新讀取第一頁。</summary>
    private Task ReloadAsync() => RunAsync(async () =>
    {
        DateTimeOffset now = _audit.Time.GetUtcNow();
        DateTimeOffset? from = _period.Value switch
        {
            AiAuditPeriod.LastDay => now.AddDays(-1),
            AiAuditPeriod.LastWeek => now.AddDays(-7),
            _ => null,
        };
        var query = new AiAccessAuditQuery(_client.Value, from, Limit: PageSize);
        HasNewEntries = false;
        if (await ReadAsync(query) is not { } page)
        {
            return;
        }

        _query = query;
        Entries.Clear();
        Show(page);
    });

    private Task LoadMoreAsync() => RunAsync(async () =>
    {
        if (_query is not { } query || !_hasMore || Entries.Count == 0)
        {
            return;
        }

        if (await ReadAsync(query with { Before = Entries[^1].Id }) is { } page)
        {
            Show(page);
        }
    });

    /// <summary>讀取一頁；讀不到時記錄並就地說明，傳回 <see langword="null"/>。</summary>
    private async Task<AiAccessAuditPage?> ReadAsync(AiAccessAuditQuery query)
    {
        try
        {
            return await _audit.Audit.ReadAsync(query, Context.Lifetime);
        }
#pragma warning disable CA1031 // 讀取失敗就地說明，不讓例外離開介面
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            Services.ReportFailure?.Invoke(exception);
            Message = AiAccessStrings.Get("Audit.LoadFailed");
            return null;
        }
    }

    private void Show(AiAccessAuditPage page)
    {
        TimeZoneInfo zone = _audit.Time.LocalTimeZone;
        foreach (AiAccessAuditEntry entry in page.Entries)
        {
            Entries.Add(new AiAuditEntryViewModel(entry, zone));
        }

        HasMore = page.NextBefore is not null;
        _isLoaded = true;
        OnPropertyChanged(nameof(EmptyText));
    }

    private async Task ClearAsync()
    {
        AiClientKind? client = _client.Value;
        string message = client is { } kind
            ? AiAccessStrings.Format("Audit.Clear.Message.Client", ClientText(kind))
            : AiAccessStrings.Get("Audit.Clear.Message.All");
        if (!await ConfirmAsync(AiAccessStrings.Get("Audit.Clear.Title"), message, AiAccessStrings.Get("Audit.Clear.Primary"), destructive: true))
        {
            return;
        }

        int? cleared = null;
        await RunAsync(async () => cleared = await _audit.Audit.ClearAsync(client, Context.Lifetime));
        if (cleared is not { } count)
        {
            return;
        }

        await ReloadAsync();
        Message ??= AiAccessStrings.Format("Audit.Cleared", count);
    }

    private void OnAuditChanged(object? sender, EventArgs e) => Services.Ui.Post(
        _ =>
        {
            if (!IsDisposed && _isLoaded)
            {
                HasNewEntries = true;
            }
        },
        null);
}
