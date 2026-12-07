using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Sending;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Outbox;

/// <summary>
/// 以強制回應的方式顯示寄送時間的選擇器（待寄匣的「變更時間」），由桌面程式實作。
/// 選擇器在 <see cref="SendLaterPickerViewModel.Result"/> 完成時關閉；使用者關閉或按 Esc 時呼叫
/// <see cref="SendLaterPickerViewModel.Cancel"/>。
/// </summary>
public interface IOutboxSendTimePresenter
{
    void Show(SendLaterPickerViewModel picker);
}

/// <summary>待寄匣需要的服務。</summary>
/// <param name="Reader">寄送的讀取：清單、詳細區與合法的動作都只依它。</param>
/// <param name="Commands">寄送的命令。</param>
/// <param name="CopyCommands">核對與重試寄件副本的命令。</param>
/// <param name="Drafts">捨棄寄送之後刪除它回到編輯中的草稿。</param>
/// <param name="Launcher">返回草稿之後開啟草稿的入口；第一次需要時才取得（開啟入口本身依賴寄送的處理）。</param>
/// <param name="Directory">帳號的名稱。</param>
/// <param name="Sync">帳號的同步狀態：離線的帳號，待送出的狀態文字是「等待連線」。</param>
/// <param name="Workspace">工作脈絡：待寄匣取代清單與閱讀區的顯示、焦點的區域。</param>
/// <param name="Confirmations">重複寄送、捨棄與以目前設定重試的確認對話框。</param>
/// <param name="Toasts">動作結果的短暫通知。</param>
/// <param name="Attention">標題列的需要處理；需要處理的每一列一個項目。</param>
/// <param name="SendTime">變更時間的選擇器。</param>
/// <param name="Time">現在的時間與本地時區；倒數每秒以它的計時器更新。</param>
/// <param name="Ui">介面執行緒的同步內容；寄送、帳號目錄的通知與計時器都轉到這裡。</param>
public sealed record OutboxServices(
    ISubmissionReader Reader,
    ISubmissionCommands Commands,
    ISentCopyCommands CopyCommands,
    IDraftService Drafts,
    Func<IComposeLauncher> Launcher,
    IMailboxDirectory Directory,
    SyncStatusViewModel Sync,
    WorkspaceContext Workspace,
    ConfirmationService Confirmations,
    ToastService Toasts,
    AttentionService Attention,
    IOutboxSendTimePresenter SendTime,
    TimeProvider Time,
    SynchronizationContext Ui)
{
    /// <summary>讀取或動作的非預期失敗（記錄用）；預設忽略。使用者看到的是「無法完成這個動作」的短暫通知。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}

/// <summary>
/// 待寄匣：資料夾窗格最上方的固定項目（有寄送時才出現，需要處理的數量是徽章）、等待／需要處理／完成三組清單、
/// 選取一列時的詳細區與它的合法動作，以及標題列的需要處理項目。
/// </summary>
/// <remarks>
/// <para>
/// 介面不推測狀態：清單、狀態文字與可以採取的動作都來自 <see cref="ISubmissionReader"/>，每個動作的結果以命令的回傳顯示，
/// 不允許時說明目前的狀態。沒有不分狀態的全部重送。寄送的通知可能在任何執行緒、短時間內多次引發，
/// 讀取進行中的通知合併成讀取結束後的再一次。
/// </para>
/// <para>只能在介面執行緒上使用。</para>
/// </remarks>
public sealed class OutboxViewModel : ObservableObject, IDisposable
{
    /// <summary>登記需要處理的項目的來源名稱。項目識別碼與寄送的通知相同（<see cref="SendCoordinator.AttentionItem"/>），所以同一筆寄送只算一次。</summary>
    public const string AttentionSource = "outbox";

    private static readonly OutboxGroup[] GroupOrder = [OutboxGroup.Waiting, OutboxGroup.Attention, OutboxGroup.Done];
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);

    private readonly OutboxServices _services;
    private readonly Dictionary<SubmissionId, OutboxRowViewModel> _rowsById = [];
    private Dictionary<AccountId, string> _accountNames = [];
    private HashSet<AccountId> _paused = [];
    private CancellationToken _cancellation = CancellationToken.None;
    private OutboxRowViewModel? _selectedRow;
    private OutboxDetailViewModel? _detail;
    private SubmissionId? _pendingSelection;
    private string? _pausedNotice;
    private ITimer? _ticker;
    private bool _namesStale = true;
    private bool _activated;
    private bool _running;
    private bool _again;
    private bool _syncing;
    private bool _busy;
    private bool _disposed;

    public OutboxViewModel(OutboxServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <summary>「待寄匣」。</summary>
    public string Title { get; } = OutboxStrings.Get("Title");

    /// <summary>待寄匣中沒有郵件時的說明。</summary>
    public string EmptyText { get; } = OutboxStrings.Get("Empty");

    /// <summary>沒有選取任何一列時詳細區的說明。</summary>
    public string NoSelectionText { get; } = OutboxStrings.Get("NoSelection");

    /// <summary>清單的輔助名稱。</summary>
    public string ListName { get; } = OutboxStrings.Get("List.Name");

    /// <summary>詳細區的輔助名稱。</summary>
    public string DetailName { get; } = OutboxStrings.Get("Detail.Name");

    /// <summary>清單的列，依等待、需要處理、完成分組，組內依建立的順序；以 <see cref="OutboxRowViewModel.GroupTitle"/> 分組顯示。</summary>
    public ObservableCollection<OutboxRowViewModel> Rows { get; } = [];

    /// <summary>有任何寄送：資料夾窗格的固定項目只在這時出現。</summary>
    public bool HasEntries => Rows.Count > 0;

    /// <summary>需要處理的列數：固定項目的徽章。</summary>
    public int AttentionCount => Rows.Count(row => row.NeedsAttention);

    /// <summary>待寄匣正顯示在工作區中：固定項目是目前所在的項目。</summary>
    public bool IsCurrent => _services.Workspace.IsOutboxShown;

    /// <summary>固定項目的輔助名稱：有需要處理的列時加上數量。</summary>
    public string NavigationName => AttentionCount > 0 ? OutboxStrings.Format("Nav.NameWithCount", AttentionCount) : Title;

    /// <summary>有帳號的寄件暫停時的說明列；沒有時為 <see langword="null"/>。</summary>
    public string? PausedNotice
    {
        get => _pausedNotice;
        private set => SetProperty(ref _pausedNotice, value);
    }

    /// <summary>
    /// 選取的列。清單重新排列時清單控制項會暫時清除選取，這時的設定被忽略，排列完成後再以這個屬性的變更通知選回原本的列。
    /// </summary>
    public OutboxRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!_syncing)
            {
                Select(value);
            }
        }
    }

    /// <summary>選取的列的詳細區；沒有選取時為 <see langword="null"/>。</summary>
    public OutboxDetailViewModel? Detail
    {
        get => _detail;
        private set => SetProperty(ref _detail, value);
    }

    /// <summary>最近一次讀取；供呼叫端等待。讀取的失敗交給 <see cref="OutboxServices.ReportFailure"/>，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>讀取一次並開始追蹤寄送、帳號目錄與帳號狀態的改變。只呼叫一次。</summary>
    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        if (_activated)
        {
            return CurrentLoad;
        }

        _activated = true;
        _cancellation = cancellationToken;
        _services.Reader.Changed += OnSourceChanged;
        _services.Directory.Changed += OnDirectoryChanged;
        _services.Sync.StatusChanged += OnStatusChanged;
        _services.Workspace.PropertyChanged += OnWorkspaceChanged;
        Refresh();
        return CurrentLoad;
    }

    /// <summary>
    /// 在工作區中顯示待寄匣。指定寄送時選取它的那一列（還沒讀到時在下一次讀取後選取）；
    /// <paramref name="focusList"/> 時把鍵盤焦點移到清單（標題列的需要處理以它到達那一列）。
    /// </summary>
    public void Open(SubmissionId? select = null, bool focusList = false)
    {
        _services.Workspace.ShowOutbox();
        if (select is { } id)
        {
            if (_rowsById.TryGetValue(id, out OutboxRowViewModel? row))
            {
                Select(row);
            }
            else
            {
                _pendingSelection = id;
                Refresh();
            }
        }

        if (focusList)
        {
            _services.Workspace.Focus.MoveTo(FocusRegion.List);
        }
    }

    /// <summary>
    /// 對一筆寄送執行一個動作：需要確認的先顯示對話框（預設取消；取消時不呼叫服務），結果以短暫通知說明。
    /// 動作不在讀取模型列出的合法動作中、或服務回報不允許時，說明目前的狀態；寄送已不存在時說明它已不在待寄匣。
    /// 一次只執行一個動作，執行中再要求的動作被忽略。
    /// </summary>
    public async Task ExecuteAsync(SubmissionId submission, SubmissionAction action)
    {
        if (_busy || _disposed)
        {
            return;
        }

        _busy = true;
        try
        {
            if (!_rowsById.TryGetValue(submission, out OutboxRowViewModel? row))
            {
                ShowToast(OutboxStrings.Get("NotFound"));
                return;
            }

            OutboxEntry entry = row.Entry;
            if (!entry.Actions.Contains(action))
            {
                ShowToast(OutboxText.NotAllowed(action, entry.State));
                return;
            }

            await RunAsync(entry, action);
        }
        catch (OperationCanceledException)
        {
            // 應用程式關閉中
        }
#pragma warning disable CA1031 // 動作的非預期失敗不得讓應用程式結束；記錄並以短暫通知告知
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            ShowToast(OutboxStrings.Get("Failed"));
        }
        finally
        {
            _busy = false;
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
        _services.Reader.Changed -= OnSourceChanged;
        _services.Directory.Changed -= OnDirectoryChanged;
        _services.Sync.StatusChanged -= OnStatusChanged;
        _services.Workspace.PropertyChanged -= OnWorkspaceChanged;
        _ticker?.Dispose();
        _ticker = null;
        _services.Attention.Withdraw(AttentionSource);
    }

    private async Task RunAsync(OutboxEntry entry, SubmissionAction action)
    {
        SubmissionId id = entry.Id;
        SubmissionCommandResult result;
        string? completedText = null;
        switch (action)
        {
            case SubmissionAction.SendNow:
                // 還原前未寄出的郵件可能已由原來的設定檔寄出（備份時正在提交），與還原核對頁一樣先確認
                if (entry.AttentionReason == SubmissionAttentionReason.Restored
                    && !await ConfirmAsync("SendRestored.Title", "SendRestored.Message", "SendRestored.Primary", destructive: false))
                {
                    return;
                }

                result = await _services.Commands.SendNowAsync(id, _cancellation);
                break;

            case SubmissionAction.Reschedule:
                var picker = new SendLaterPickerViewModel(_services.Time);
                _services.SendTime.Show(picker);
                if (await picker.Result is not { } sendAt)
                {
                    return;
                }

                try
                {
                    result = await _services.Commands.RescheduleAsync(id, sendAt, _cancellation);
                }
                catch (ArgumentOutOfRangeException)
                {
                    // 選擇之後到寫入之前時間已經過了
                    ShowToast(OutboxStrings.Get("TimeNotInFuture"));
                    return;
                }

                completedText = OutboxStrings.Format("Done.Reschedule", OutboxText.FullTime(sendAt, _services.Time.LocalTimeZone));
                break;

            case SubmissionAction.Retry:
                if (entry.AttentionReason is SubmissionAttentionReason.AccountDisabled or SubmissionAttentionReason.OutgoingSettingsChanged
                    && !await ConfirmAsync("RetrySettings.Title", "RetrySettings.Message." + entry.AttentionReason, "RetrySettings.Primary", destructive: false))
                {
                    return;
                }

                result = await _services.Commands.RetryAsync(id, _cancellation);
                break;

            case SubmissionAction.Reconcile:
                result = await _services.CopyCommands.ReconcileAsync(id, _cancellation);
                break;

            case SubmissionAction.ConfirmSent:
                result = await _services.Commands.ConfirmSentAsync(id, _cancellation);
                break;

            case SubmissionAction.Resend:
                if (!await ConfirmAsync("Resend.Title", "Resend.Message", "Resend.Primary", destructive: true))
                {
                    return;
                }

                result = await _services.Commands.ResendAsync(id, _cancellation);
                break;

            case SubmissionAction.ReturnToDraft:
                if (entry.State == SubmissionState.OutcomeUnknown
                    && !await ConfirmAsync("ReturnUnknown.Title", "ReturnUnknown.Message", "ReturnUnknown.Primary", destructive: true))
                {
                    return;
                }

                result = await _services.Commands.ReturnToDraftAsync(id, _cancellation);
                if (result.Succeeded && (result.Draft ?? entry.Draft) is { } draft)
                {
                    bool opened = await _services.Launcher().OpenDraftAsync(draft, _cancellation);
                    completedText = OutboxStrings.Get(opened ? "Done.ReturnToDraft" : "Done.ReturnToDraftNotOpened");
                }

                break;

            case SubmissionAction.Discard:
                if (!await ConfirmAsync("Discard.Title", "Discard.Message", "Discard.Primary", destructive: true))
                {
                    return;
                }

                result = await _services.Commands.DiscardAsync(id, _cancellation);
                if (result.Succeeded && (result.Draft ?? entry.Draft) is { } discarded)
                {
                    // 寄送被刪除時草稿回到編輯中；捨棄的是整封郵件，所以接著捨棄草稿
                    await _services.Drafts.DiscardAsync(discarded, _cancellation);
                }

                break;

            case SubmissionAction.RetryCopy:
                result = await _services.CopyCommands.RetryCopyAsync(id, _cancellation);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }

        ShowToast(result.Status switch
        {
            SubmissionCommandStatus.Completed => completedText ?? OutboxStrings.Get("Done." + action),
            SubmissionCommandStatus.NotAllowed => OutboxText.NotAllowed(action, result.State),
            _ => OutboxStrings.Get("NotFound"),
        });
    }

    private async Task<bool> ConfirmAsync(string title, string message, string primary, bool destructive)
    {
        ConfirmationResult result = await _services.Confirmations.ConfirmAsync(
            new ConfirmationRequest(OutboxStrings.Get(title), OutboxStrings.Get(message), OutboxStrings.Get(primary))
            {
                IsDestructive = destructive,
            });
        return result.Choice == ConfirmationChoice.Primary;
    }

    private void ShowToast(string text) => _services.Toasts.Show(new Toast(text));

    private void OnSourceChanged(object? sender, EventArgs e) => _services.Ui.Post(_ => Refresh(), null);

    private void OnDirectoryChanged(object? sender, EventArgs e) => _services.Ui.Post(
        _ =>
        {
            _namesStale = true;
            Refresh();
        },
        null);

    /// <summary>帳號離線與否只影響待送出的狀態文字，不需要重新讀取。</summary>
    private void OnStatusChanged(object? sender, EventArgs e) => UpdateTexts();

    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceContext.IsOutboxShown))
        {
            OnPropertyChanged(nameof(IsCurrent));
        }
    }

    /// <summary>重新讀取一次；已經在讀取時只記下要再讀一次，通知因此合併。</summary>
    private void Refresh()
    {
        if (_disposed || !_activated)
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
                await LoadAsync();
            }
            while (_again && !_disposed);
        }
        catch (OperationCanceledException)
        {
            // 應用程式關閉中
        }
#pragma warning disable CA1031 // 讀取失敗的回報方式由呼叫端決定；不讓它成為未觀察的例外
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
        }
        finally
        {
            _running = false;
        }
    }

    private async Task LoadAsync()
    {
        if (_namesStale)
        {
            _namesStale = false;
            MailboxDirectory directory = await _services.Directory.GetAsync(_cancellation);
            _accountNames = directory.Accounts.ToDictionary(
                entry => entry.Account.Id,
                entry => string.IsNullOrWhiteSpace(entry.Account.Name) ? entry.Account.Address : entry.Account.Name);
        }

        IReadOnlyList<OutboxEntry> entries = await _services.Reader.ListAsync(_cancellation);
        var paused = new HashSet<AccountId>();
        foreach (AccountId account in entries.Select(entry => entry.Account).Distinct())
        {
            if (await _services.Reader.IsSendingPausedAsync(account, _cancellation))
            {
                paused.Add(account);
            }
        }

        if (!_disposed)
        {
            Apply(entries, paused);
        }
    }

    private void Apply(IReadOnlyList<OutboxEntry> entries, HashSet<AccountId> paused)
    {
        _paused = paused;
        var desired = new List<OutboxRowViewModel>(entries.Count);
        var seen = new HashSet<SubmissionId>();
        bool regrouped = false;
        foreach (OutboxGroup group in GroupOrder)
        {
            foreach (OutboxEntry entry in entries.Where(entry => OutboxText.GroupOf(entry) == group))
            {
                if (!_rowsById.TryGetValue(entry.Id, out OutboxRowViewModel? row))
                {
                    row = new OutboxRowViewModel(entry);
                    _rowsById[entry.Id] = row;
                }

                regrouped |= row.Group != group;
                row.Update(entry, AccountName(entry.Account));
                seen.Add(entry.Id);
                desired.Add(row);
            }
        }

        foreach (SubmissionId gone in _rowsById.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            _rowsById.Remove(gone);
        }

        bool hadEntries = HasEntries;
        // 換組的列即使順序不變也要重新加入，分組顯示才會跟著改變
        bool rebuilt = regrouped || !Rows.SequenceEqual(desired);
        if (rebuilt)
        {
            _syncing = true;
            try
            {
                Rows.Clear();
                foreach (OutboxRowViewModel row in desired)
                {
                    Rows.Add(row);
                }
            }
            finally
            {
                _syncing = false;
            }
        }

        SubmissionId? wanted = _pendingSelection ?? _selectedRow?.Id;
        _pendingSelection = null;
        OutboxRowViewModel? selection = wanted is { } id ? _rowsById.GetValueOrDefault(id) : null;
        if (!Select(selection) && rebuilt)
        {
            // 清單控制項在重新排列時清除了選取；同一列再通知一次讓它選回來
            OnPropertyChanged(nameof(SelectedRow));
        }

        PausedNotice = paused.Count == 0
            ? null
            : OutboxStrings.Format("Paused", string.Join(OutboxStrings.Get("ListSeparator"), paused.Select(AccountName)));
        if (hadEntries != HasEntries)
        {
            OnPropertyChanged(nameof(HasEntries));
        }

        OnPropertyChanged(nameof(AttentionCount));
        OnPropertyChanged(nameof(NavigationName));
        UpdateTexts();
        UpdateAttention();
        UpdateTicker();
    }

    /// <summary>選取一列並更新詳細區；選取確實改變時傳回真。</summary>
    private bool Select(OutboxRowViewModel? row)
    {
        bool changed = SetProperty(ref _selectedRow, row, nameof(SelectedRow));
        if (row is null)
        {
            Detail = null;
        }
        else
        {
            if (Detail?.Id != row.Id)
            {
                Detail = new OutboxDetailViewModel(row.Id, ExecuteAsync);
            }

            UpdateDetail(row);
        }

        return changed;
    }

    private void UpdateDetail(OutboxRowViewModel row)
    {
        OutboxEntry entry = row.Entry;
        Detail?.Update(
            entry,
            row.Account,
            row.Status,
            OutboxText.SubmissionLines(entry, _services.Time.LocalTimeZone, _paused.Contains(entry.Account)),
            entry.Actions);
    }

    /// <summary>重算每一列的狀態文字與時間（倒數每秒、帳號連線狀態改變時），詳細區的狀態跟著更新。</summary>
    private void UpdateTexts()
    {
        if (_disposed)
        {
            return;
        }

        DateTimeOffset now = _services.Time.GetUtcNow();
        TimeZoneInfo zone = _services.Time.LocalTimeZone;
        foreach (OutboxRowViewModel row in Rows)
        {
            OutboxEntry entry = row.Entry;
            row.SetTexts(
                OutboxText.Status(entry, now, zone, entry.State == SubmissionState.Queued && _services.Sync.IsOffline(entry.Account)),
                OutboxText.RowTime(entry, now, zone));
        }

        if (_selectedRow is { } selected && Detail?.Id == selected.Id)
        {
            Detail.SetStatus(selected.Status);
        }
    }

    /// <summary>
    /// 需要處理的每一列一個項目（結果待確認、需要處理、寄件副本失敗）：標題是主旨，說明是狀態文字，主要的動作是開啟待寄匣並選取那一列。
    /// 結果待確認與還原前未寄出的郵件可能重複寄送，排在最前面。
    /// </summary>
    private void UpdateAttention() => _services.Attention.Replace(
        AttentionSource,
        [.. Rows.Where(row => row.NeedsAttention).Select(AttentionItemOf)]);

    private AttentionItem AttentionItemOf(OutboxRowViewModel row)
    {
        OutboxEntry entry = row.Entry;
        SubmissionId id = row.Id;
        bool risky = entry.State == SubmissionState.OutcomeUnknown || entry.AttentionReason == SubmissionAttentionReason.Restored;
        return new AttentionItem(
            SendCoordinator.AttentionKind,
            SendCoordinator.AttentionEntity(id),
            row.Subject,
            AttentionStrings.Format("Outbox.Description", row.Status, row.Account),
            entry.AcceptedAt ?? entry.CreatedAt,
            AttentionSeverity.Error,
            risky ? AttentionPriority.DataAtRisk : AttentionPriority.Normal,
            AttentionAction.Of(AttentionStrings.Get("Outbox.Action"), () => Open(id, focusList: true)));
    }

    /// <summary>有送出前倒數的列時每秒更新一次狀態文字；沒有時停止計時。</summary>
    private void UpdateTicker()
    {
        bool counting = Rows.Any(row => OutboxText.IsCountingDown(row.Entry));
        if (counting && _ticker is null)
        {
            _ticker = _services.Time.CreateTimer(_ => _services.Ui.Post(_ => UpdateTexts(), null), null, TickInterval, TickInterval);
        }
        else if (!counting && _ticker is not null)
        {
            _ticker.Dispose();
            _ticker = null;
        }
    }

    private string AccountName(AccountId account) =>
        _accountNames.TryGetValue(account, out string? name) ? name : OutboxStrings.Get("UnknownAccount");
}
