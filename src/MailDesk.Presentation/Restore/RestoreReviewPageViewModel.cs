using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Restore;
using MailDesk.Core.Sending;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Outbox;
using MailDesk.Presentation.Sending;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Restore;

/// <summary>還原核對頁需要的服務。</summary>
/// <param name="Review">還原核對的摘要與恢復。</param>
/// <param name="Submissions">寄送的讀取：還原前未寄出的郵件（需要處理，原因是還原）與它們合法的動作。</param>
/// <param name="Commands">寄送的命令：沿用待寄匣的立即寄送、變更時間、返回草稿與捨棄。</param>
/// <param name="Drafts">捨棄寄送之後刪除它回到編輯中的草稿。</param>
/// <param name="Launcher">返回草稿之後開啟草稿的入口；第一次需要時才取得。</param>
/// <param name="SendTime">選擇寄送時間的選擇器（與待寄匣的「變更時間」相同）。</param>
/// <param name="Time">現在的時間與本地時區。</param>
/// <param name="Ui">介面執行緒的同步內容；還原核對的通知轉到這裡。</param>
public sealed record RestoreReviewServices(
    IRestoreReview Review,
    ISubmissionReader Submissions,
    ISubmissionCommands Commands,
    IDraftService Drafts,
    Func<IComposeLauncher> Launcher,
    IOutboxSendTimePresenter SendTime,
    TimeProvider Time,
    SynchronizationContext Ui)
{
    /// <summary>讀取或動作的非預期失敗（記錄用）；預設忽略。使用者看到的是頁面上「無法完成這個動作」的說明。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}

/// <summary>還原核對頁顯示的內容。</summary>
public enum RestoreReviewMode
{
    /// <summary>還沒讀到摘要。</summary>
    Loading,

    /// <summary>這個設定檔不是由備份還原的：只顯示說明。</summary>
    NotRestored,

    /// <summary>還原後暫停中：來源、還原前未寄出的郵件、還沒送到伺服器的郵件操作與恢復。</summary>
    Held,

    /// <summary>已經恢復：只顯示恢復的時間。</summary>
    Released,
}

/// <summary>還原前未寄出的郵件的動作。</summary>
public enum RestoreSubmissionAction
{
    /// <summary>返回草稿並以撰寫檢視開啟（待寄匣的「返回草稿」）。</summary>
    Open,

    /// <summary>刪除寄送與它的草稿（待寄匣的「捨棄」），先確認。</summary>
    Delete,

    /// <summary>回到待送出（待寄匣的「立即寄送」），先確認可能重複寄送；暫停中要等恢復之後才寄出。</summary>
    SendNow,

    /// <summary>重新選擇寄送時間，改為延後寄送（待寄匣的「變更時間」）。</summary>
    ChooseTime,
}

/// <summary>
/// 設定中心「資料與維護」的「還原核對」頁：還原的來源、還原前未寄出的郵件（逐筆返回草稿並開啟、刪除、立即寄送或選擇寄送時間）、
/// 還沒送到伺服器的郵件操作（全部捨棄或保留）與「恢復同步與遠端寫入」（確認之後解除暫停，之後不能再回到暫停）。
/// 不是由還原建立的設定檔只說明這一點；已經恢復時只顯示恢復的時間。
/// </summary>
/// <remarks>
/// 頁面只依讀取到的摘要與寄送顯示，不推測狀態：每個動作的結果以命令的回傳說明，之後重新讀取。寄送與暫停的通知可能在任何執行緒、
/// 短時間內多次引發，讀取進行中的通知合併成讀取結束後的再一次。一次只執行一個動作。只能在介面執行緒上使用。
/// </remarks>
public sealed class RestoreReviewPageViewModel : ObservableObject, ISettingsCenterPage
{
    /// <summary>頁面識別碼；設定中心與需要處理中心以它開啟這一頁。</summary>
    public const string PageId = "restoreReview";

    /// <summary>在「資料與維護」中的順序：排在備份與還原之後。</summary>
    public const int PageOrder = 300;

    /// <summary>可以搜尋的項目的識別碼。</summary>
    public const string OriginItemId = "origin";

    /// <inheritdoc cref="OriginItemId"/>
    public const string SubmissionsItemId = "heldSubmissions";

    /// <inheritdoc cref="OriginItemId"/>
    public const string OperationsItemId = "unfinishedOperations";

    /// <inheritdoc cref="OriginItemId"/>
    public const string ResumeItemId = "resume";

    private readonly RestoreReviewServices _services;
    private readonly SettingsCenterPageContext _context;
    private RestoreReviewSummary? _summary;
    private RestoreReviewMode _mode = RestoreReviewMode.Loading;
    private string? _statusText;
    private string? _originText;
    private string? _message;
    private bool _discardOperations = true;
    private bool _subscribed;
    private bool _running;
    private bool _again;
    private bool _busy;
    private bool _disposed;

    /// <param name="services">服務。</param>
    /// <param name="context">設定中心提供的環境：確認對話框與關閉時的取消。</param>
    public RestoreReviewPageViewModel(RestoreReviewServices services, SettingsCenterPageContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        _services = services;
        _context = context;
        _statusText = RestoreStrings.Get("Loading");
        ResumeCommand = new AsyncRelayCommand(ResumeAsync, () => IsHeld && !_busy);
    }

    /// <summary>登錄到設定中心的資料：分類「資料與維護」、順序 300、標題與可以搜尋的項目。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.DataAndMaintenance,
        PageOrder,
        () => RestoreStrings.Get("Page.Title"),
        SearchEntries);

    public string Id => PageId;

    public string Title { get; } = RestoreStrings.Get("Page.Title");

    public string OriginTitle { get; } = RestoreStrings.Get("Origin.Title");

    public string OriginDescription { get; } = RestoreStrings.Get("Origin.Description");

    public string SubmissionsTitle { get; } = RestoreStrings.Get("Submissions.Title");

    public string SubmissionsDescription { get; } = RestoreStrings.Get("Submissions.Description");

    public string OperationsTitle { get; } = RestoreStrings.Get("Operations.Title");

    public string OperationsDescription { get; } = RestoreStrings.Get("Operations.Description");

    public string DiscardOperationsLabel { get; } = RestoreStrings.Get("Operations.Discard");

    public string KeepOperationsLabel { get; } = RestoreStrings.Get("Operations.Keep");

    public string ResumeTitle { get; } = RestoreStrings.Get("Resume.Title");

    public string ResumeDescription { get; } = RestoreStrings.Get("Resume.Description");

    public string ResumeLabel { get; } = RestoreStrings.Get("Resume.Button");

    /// <summary>頁面顯示的內容。</summary>
    public RestoreReviewMode Mode
    {
        get => _mode;
        private set
        {
            if (SetProperty(ref _mode, value))
            {
                OnPropertyChanged(nameof(IsHeld));
                OnPropertyChanged(nameof(HoldText));
                ResumeCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>還原後暫停中：核對的內容與恢復只在這時顯示。</summary>
    public bool IsHeld => _mode == RestoreReviewMode.Held;

    /// <summary>暫停的說明；不在暫停中時為 <see langword="null"/>。</summary>
    public string? HoldText => IsHeld ? RestoreStrings.Get("Held") : null;

    /// <summary>不在暫停中時的唯一說明（讀取中、不是由還原建立、已經恢復）；暫停中為 <see langword="null"/>。</summary>
    public string? StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>還原的來源：備份建立的時間、範圍、版本與還原的時間；不是由還原建立時為 <see langword="null"/>。</summary>
    public string? OriginText
    {
        get => _originText;
        private set => SetProperty(ref _originText, value);
    }

    /// <summary>還原前未寄出、等待使用者逐筆決定的郵件，依建立的順序。</summary>
    public ObservableCollection<RestoreReviewSubmissionViewModel> Submissions { get; } = [];

    /// <summary>還原前未寄出的郵件的摘要：數量，或沒有時的說明。</summary>
    public string SubmissionsText => Submissions.Count == 0
        ? RestoreStrings.Get("Submissions.None")
        : RestoreStrings.Format("Submissions.Count", Submissions.Count);

    /// <summary>還沒送到伺服器的郵件操作數。</summary>
    public int UnfinishedOperations => _summary?.UnfinishedOperations ?? 0;

    /// <summary>有還沒送到伺服器的郵件操作：這時才顯示捨棄與保留的選擇。</summary>
    public bool HasUnfinishedOperations => UnfinishedOperations > 0;

    /// <summary>郵件操作的摘要：數量，或沒有時的說明。</summary>
    public string OperationsText => HasUnfinishedOperations
        ? RestoreStrings.Format("Operations.Count", UnfinishedOperations)
        : RestoreStrings.Get("Operations.None");

    /// <summary>恢復時捨棄還沒送到伺服器的郵件操作（預設）。與 <see cref="KeepOperations"/> 互斥。</summary>
    public bool DiscardOperations
    {
        get => _discardOperations;
        set
        {
            if (SetProperty(ref _discardOperations, value))
            {
                OnPropertyChanged(nameof(KeepOperations));
            }
        }
    }

    /// <summary>恢復時保留還沒送到伺服器的郵件操作，恢復之後送到伺服器。</summary>
    public bool KeepOperations
    {
        get => !_discardOperations;
        set => DiscardOperations = !value;
    }

    /// <summary>頁面上的說明：動作的結果、不允許的原因或失敗；下一個動作時清除。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>「恢復同步與遠端寫入」：確認之後依選擇處理郵件操作並解除暫停。只在暫停中、沒有進行中的動作時可以執行。</summary>
    public IAsyncRelayCommand ResumeCommand { get; }

    /// <summary>最近一次讀取；供呼叫端等待。讀取的失敗以 <see cref="Message"/> 說明，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>可以搜尋的項目：還原的來源、還原前未寄出的郵件、還沒送到伺服器的郵件操作與恢復。</summary>
    public static IReadOnlyList<SettingsSearchEntry> SearchEntries()
    {
        string[] keywords = RestoreStrings.Get("Page.Keywords").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return
        [
            new SettingsSearchEntry(OriginItemId, RestoreStrings.Get("Origin.Title"), RestoreStrings.Get("Origin.Description"), keywords),
            new SettingsSearchEntry(SubmissionsItemId, RestoreStrings.Get("Submissions.Title"), RestoreStrings.Get("Submissions.Description"), keywords),
            new SettingsSearchEntry(OperationsItemId, RestoreStrings.Get("Operations.Title"), RestoreStrings.Get("Operations.Description"), keywords),
            new SettingsSearchEntry(ResumeItemId, RestoreStrings.Get("Resume.Title"), RestoreStrings.Get("Resume.Description"), keywords),
        ];
    }

    /// <summary>第一次顯示時呼叫：讀取一次並開始追蹤寄送與暫停的改變。</summary>
    public Task LoadAsync()
    {
        if (!_subscribed && !_disposed)
        {
            _subscribed = true;
            _services.Review.Changed += OnReviewChanged;
        }

        Refresh();
        return CurrentLoad;
    }

    public Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    /// <summary>
    /// 對一封還原前未寄出的郵件執行一個動作：需要確認的先顯示對話框（取消時不呼叫服務），結果以 <see cref="Message"/> 說明，之後重新讀取。
    /// 動作不在讀取到的合法動作中、或服務回報不允許時說明狀態已經改變；寄送已不存在時說明它已不在待寄匣。
    /// </summary>
    public async Task ExecuteAsync(SubmissionId submission, RestoreSubmissionAction action)
    {
        if (_busy || _disposed)
        {
            return;
        }

        SetBusy(true);
        try
        {
            Message = null;
            if (Submissions.FirstOrDefault(item => item.Id == submission) is not { } item)
            {
                Message = RestoreStrings.Get("NotFound");
                return;
            }

            if (!item.Entry.Actions.Contains(Required(action)))
            {
                Message = RestoreStrings.Get("NotAllowed");
                return;
            }

            await RunAsync(item.Entry, action);
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 動作的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            Message = RestoreStrings.Get("Failed");
        }
        finally
        {
            SetBusy(false);
            Refresh();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_subscribed)
        {
            _services.Review.Changed -= OnReviewChanged;
        }
    }

    private static SubmissionAction Required(RestoreSubmissionAction action) => action switch
    {
        RestoreSubmissionAction.Open => SubmissionAction.ReturnToDraft,
        RestoreSubmissionAction.Delete => SubmissionAction.Discard,
        RestoreSubmissionAction.SendNow => SubmissionAction.SendNow,
        RestoreSubmissionAction.ChooseTime => SubmissionAction.Reschedule,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private async Task RunAsync(OutboxEntry entry, RestoreSubmissionAction action)
    {
        CancellationToken cancellation = _context.Lifetime;
        SubmissionCommandResult result;
        string? completed;
        switch (action)
        {
            case RestoreSubmissionAction.Open:
                result = await _services.Commands.ReturnToDraftAsync(entry.Id, cancellation);
                completed = null;
                if (result.Succeeded && (result.Draft ?? entry.Draft) is { } draft)
                {
                    bool opened = await _services.Launcher().OpenDraftAsync(draft, cancellation);
                    completed = RestoreStrings.Get(opened ? "Done.Open" : "Done.OpenNotOpened");
                }

                break;

            case RestoreSubmissionAction.Delete:
                if (!await ConfirmAsync("Confirm.Delete.Title", "Confirm.Delete.Message", "Confirm.Delete.Primary", destructive: true))
                {
                    return;
                }

                result = await _services.Commands.DiscardAsync(entry.Id, cancellation);
                if (result.Succeeded && (result.Draft ?? entry.Draft) is { } discarded)
                {
                    // 寄送被刪除時草稿回到編輯中；刪除的是整封郵件，所以接著捨棄草稿
                    await _services.Drafts.DiscardAsync(discarded, cancellation);
                }

                completed = RestoreStrings.Get("Done.Delete");
                break;

            case RestoreSubmissionAction.SendNow:
                if (!await ConfirmAsync("Confirm.SendNow.Title", IsHeld ? "Confirm.SendNow.Message.Held" : "Confirm.SendNow.Message", "Confirm.SendNow.Primary", destructive: false))
                {
                    return;
                }

                result = await _services.Commands.SendNowAsync(entry.Id, cancellation);
                completed = RestoreStrings.Get(IsHeld ? "Done.SendNow.Held" : "Done.SendNow");
                break;

            case RestoreSubmissionAction.ChooseTime:
                var picker = new SendLaterPickerViewModel(_services.Time);
                _services.SendTime.Show(picker);
                if (await picker.Result is not { } sendAt)
                {
                    return;
                }

                try
                {
                    result = await _services.Commands.RescheduleAsync(entry.Id, sendAt, cancellation);
                }
                catch (ArgumentOutOfRangeException)
                {
                    // 選擇之後到寫入之前時間已經過了
                    Message = RestoreStrings.Get("TimeNotInFuture");
                    return;
                }

                completed = RestoreStrings.Format(IsHeld ? "Done.ChooseTime.Held" : "Done.ChooseTime", FullTime(sendAt));
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }

        Message = result.Status switch
        {
            SubmissionCommandStatus.Completed => completed,
            SubmissionCommandStatus.NotAllowed => RestoreStrings.Get("NotAllowed"),
            _ => RestoreStrings.Get("NotFound"),
        };
    }

    private async Task ResumeAsync()
    {
        if (_busy || _disposed || !IsHeld)
        {
            return;
        }

        SetBusy(true);
        try
        {
            Message = null;
            RestoreOperationsChoice choice = _discardOperations ? RestoreOperationsChoice.Discard : RestoreOperationsChoice.Keep;
            string message = RestoreStrings.Format(
                choice == RestoreOperationsChoice.Discard ? "Confirm.Resume.Message.Discard" : "Confirm.Resume.Message.Keep",
                UnfinishedOperations);
            if (!await ConfirmTextAsync(RestoreStrings.Get("Confirm.Resume.Title"), message, RestoreStrings.Get("Confirm.Resume.Primary"), destructive: false))
            {
                return;
            }

            await _services.Review.ResumeAsync(choice, _context.Lifetime);
            Message = RestoreStrings.Get("Done.Resumed");
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 恢復失敗時暫停維持原狀；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            Message = RestoreStrings.Get("Failed");
        }
        finally
        {
            SetBusy(false);
            Refresh();
        }
    }

    private Task<bool> ConfirmAsync(string title, string message, string primary, bool destructive) =>
        ConfirmTextAsync(RestoreStrings.Get(title), RestoreStrings.Get(message), RestoreStrings.Get(primary), destructive);

    /// <summary>詢問確認；設定中心還沒有承載確認對話框時視為取消。</summary>
    private async Task<bool> ConfirmTextAsync(string title, string message, string primary, bool destructive)
    {
        if (_context.Confirmations is not { } confirmations)
        {
            return false;
        }

        ConfirmationResult result = await confirmations.ConfirmAsync(new ConfirmationRequest(title, message, primary) { IsDestructive = destructive });
        return result.Choice == ConfirmationChoice.Primary;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ResumeCommand.NotifyCanExecuteChanged();
        foreach (RestoreReviewSubmissionViewModel item in Submissions)
        {
            item.NotifyCanExecuteChanged();
        }
    }

    private bool CanAct() => !_busy && !_disposed;

    private void OnReviewChanged(object? sender, EventArgs e) => _services.Ui.Post(_ => Refresh(), null);

    /// <summary>重新讀取一次；已經在讀取時只記下要再讀一次，通知因此合併。</summary>
    private void Refresh()
    {
        if (_disposed || !_subscribed)
        {
            return;
        }

        if (_running)
        {
            _again = true;
            return;
        }

        _running = true;
        CurrentLoad = LoadLoopAsync();
    }

    private async Task LoadLoopAsync()
    {
        try
        {
            do
            {
                _again = false;
                RestoreReviewSummary summary = await _services.Review.ReadSummaryAsync(_context.Lifetime);
                IReadOnlyList<OutboxEntry> entries = summary.Hold.IsHeld ? await _services.Submissions.ListAsync(_context.Lifetime) : [];
                if (!_disposed)
                {
                    Apply(summary, entries);
                }
            }
            while (_again && !_disposed);
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 讀取失敗以頁面上的說明呈現；不讓它成為未觀察的例外
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            Message = RestoreStrings.Get("LoadFailed");
        }
        finally
        {
            _running = false;
        }
    }

    private void Apply(RestoreReviewSummary summary, IReadOnlyList<OutboxEntry> entries)
    {
        _summary = summary;
        RestoreHoldState hold = summary.Hold;
        Mode = hold switch
        {
            { IsHeld: true } => RestoreReviewMode.Held,
            { Origin: null } => RestoreReviewMode.NotRestored,
            _ => RestoreReviewMode.Released,
        };
        StatusText = Mode switch
        {
            RestoreReviewMode.NotRestored => RestoreStrings.Get("NotRestored"),
            RestoreReviewMode.Released => RestoreStrings.Format("Released", hold.ReleasedAt is { } released ? FullTime(released) : string.Empty),
            _ => null,
        };
        OriginText = hold is { IsHeld: true, Origin: { } origin }
            ? RestoreStrings.Format(
                "Origin.Text",
                FullTime(origin.BackupCreatedAt),
                RestoreStrings.Get("Scope." + origin.Scope),
                origin.AppVersion,
                hold.RestoredAt is { } restored ? FullTime(restored) : string.Empty)
            : null;

        Submissions.Clear();
        foreach (OutboxEntry entry in entries.Where(entry => entry is { State: SubmissionState.NeedsAttention, AttentionReason: SubmissionAttentionReason.Restored }))
        {
            Submissions.Add(new RestoreReviewSubmissionViewModel(entry, Describe(entry), this));
        }

        OnPropertyChanged(nameof(SubmissionsText));
        OnPropertyChanged(nameof(UnfinishedOperations));
        OnPropertyChanged(nameof(HasUnfinishedOperations));
        OnPropertyChanged(nameof(OperationsText));
    }

    private (string Subject, string Recipients, string Frozen) Describe(OutboxEntry entry) => (
        string.IsNullOrWhiteSpace(entry.Subject) ? RestoreStrings.Get("Item.NoSubject") : entry.Subject,
        entry.Recipients.Count == 0 ? RestoreStrings.Get("Item.NoRecipients") : SendingText.RecipientSummary(entry.Recipients),
        RestoreStrings.Format("Item.Frozen", FullTime(entry.CreatedAt)));

    private string FullTime(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, _services.Time.LocalTimeZone).ToString("g", CultureInfo.CurrentCulture);

    /// <summary>一列的命令經由頁面執行，同時只有一個。</summary>
    internal Task ExecuteFromItemAsync(SubmissionId submission, RestoreSubmissionAction action) => ExecuteAsync(submission, action);

    internal bool CanExecuteFromItem() => CanAct();
}

/// <summary>還原核對頁上一封還原前未寄出的郵件：主旨、收件者摘要、按下寄送的時間與四個動作。</summary>
public sealed class RestoreReviewSubmissionViewModel : ObservableObject
{
    private readonly RestoreReviewPageViewModel _page;

    internal RestoreReviewSubmissionViewModel(OutboxEntry entry, (string Subject, string Recipients, string Frozen) texts, RestoreReviewPageViewModel page)
    {
        Entry = entry;
        Subject = texts.Subject;
        Recipients = texts.Recipients;
        FrozenText = texts.Frozen;
        _page = page;
        OpenCommand = Command(RestoreSubmissionAction.Open);
        DeleteCommand = Command(RestoreSubmissionAction.Delete);
        SendNowCommand = Command(RestoreSubmissionAction.SendNow);
        ChooseTimeCommand = Command(RestoreSubmissionAction.ChooseTime);
    }

    /// <summary>寄送。</summary>
    public SubmissionId Id => Entry.Id;

    /// <summary>讀取到的寄送（含合法的動作）。</summary>
    public OutboxEntry Entry { get; }

    public string Subject { get; }

    public string Recipients { get; }

    public string FrozenText { get; }

    public string OpenLabel { get; } = RestoreStrings.Get("Item.Open");

    public string DeleteLabel { get; } = RestoreStrings.Get("Item.Delete");

    public string SendNowLabel { get; } = RestoreStrings.Get("Item.SendNow");

    public string ChooseTimeLabel { get; } = RestoreStrings.Get("Item.ChooseTime");

    /// <summary>返回草稿並開啟。</summary>
    public IAsyncRelayCommand OpenCommand { get; }

    /// <summary>刪除（先確認）。</summary>
    public IAsyncRelayCommand DeleteCommand { get; }

    /// <summary>立即寄送（先確認）。</summary>
    public IAsyncRelayCommand SendNowCommand { get; }

    /// <summary>選擇寄送時間。</summary>
    public IAsyncRelayCommand ChooseTimeCommand { get; }

    internal void NotifyCanExecuteChanged()
    {
        OpenCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        SendNowCommand.NotifyCanExecuteChanged();
        ChooseTimeCommand.NotifyCanExecuteChanged();
    }

    private AsyncRelayCommand Command(RestoreSubmissionAction action) =>
        new(() => _page.ExecuteFromItemAsync(Id, action), _page.CanExecuteFromItem);
}
