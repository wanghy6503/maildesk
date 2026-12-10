using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Calendar;

/// <summary>行事曆中可以由命令、工具列或詳情觸發的編輯動作（可用性與原因依它區分）。</summary>
public enum CalendarEventAction
{
    /// <summary>新增事件（開啟編輯器）。</summary>
    New,

    /// <summary>編輯選取的事件（開啟編輯器）。</summary>
    Edit,

    /// <summary>刪除選取的事件。</summary>
    Delete,

    /// <summary>以鍵盤移動或調整選取的事件。</summary>
    Move,

    /// <summary>復原行事曆的最近一個動作。</summary>
    Undo,

    /// <summary>重做行事曆的最近一個復原。</summary>
    Redo,
}

/// <summary>
/// 行事曆檢視中的事件修改：拖曳與鍵盤的移動和調整、刪除、從時間格建立、復原與重做，以及動作之後帶「復原」的短暫通知。
/// 移動只改時間：以看到的值（<see cref="ICalendarEditing.LoadAsync"/>）計算改成的值，重複的事件先詢問範圍，再交給編輯服務；
/// 排入之後重新查詢（結果立即顯示，送出在背景），其他結果說明原因，事件回到原位。只有主辦人能移動；來賓與唯讀的事件說明原因。
/// </summary>
public sealed partial class CalendarViewModel
{
    private readonly Dictionary<CalendarEventKey, Task<CalendarEventRole>> _roles = [];
    private IAsyncRelayCommand? _newEventCommand;
    private IAsyncRelayCommand? _editSelectedCommand;
    private IAsyncRelayCommand? _deleteSelectedCommand;
    private bool _isChanging;

    /// <summary>重複事件的範圍的詢問（拖曳、鍵盤的移動與刪除）；檢視以強制回應的區塊顯示它。</summary>
    public CalendarScopePromptViewModel ScopePrompt { get; } = new();

    /// <summary>可以拖曳與以鍵盤移動事件（有事件的編輯服務與時區）。</summary>
    public bool CanMoveEvents => _services.Editing is not null && _services.TimeZones is not null;

    /// <summary>可以從檢視刪除事件（有事件的編輯服務與確認對話框）。</summary>
    public bool CanDeleteEvents => _services.Editing is not null && _services.Confirmations is not null;

    /// <summary>行事曆的復原堆疊有可以復原的項目。</summary>
    public bool CanUndo => _services.Undo?.CanUndo == true;

    /// <summary>行事曆的復原堆疊有可以重做的項目。</summary>
    public bool CanRedo => _services.Undo?.CanRedo == true;

    /// <summary>最近一次移動、刪除、復原或重做；供呼叫端與測試等待，這個工作本身不會失敗。</summary>
    public Task CurrentChange { get; private set; } = Task.CompletedTask;

    public string NewEventLabel { get; } = CalendarStrings.Get("Toolbar.NewEvent");

    public string DetailsActionsName { get; } = CalendarStrings.Get("Details.Actions");

    /// <summary>工具列的「新增事件」：以預設的時間開啟新事件的編輯器。</summary>
    public IAsyncRelayCommand NewEventCommand => _newEventCommand ??= new AsyncRelayCommand(() => NewEventAsync(), () => CanEditEvents);

    /// <summary>詳情的「編輯」（來賓是「編輯提醒」）：開啟選取的事件的編輯器。</summary>
    public IAsyncRelayCommand EditSelectedCommand => _editSelectedCommand ??= new AsyncRelayCommand(() => EditAsync(), () => CanEditEvents);

    /// <summary>詳情的「刪除」（來賓是「從我的行事曆移除」）。</summary>
    public IAsyncRelayCommand DeleteSelectedCommand => _deleteSelectedCommand ??= new AsyncRelayCommand(() => DeleteAsync(), () => CanDeleteEvents);

    /// <summary>
    /// 動作此刻不能執行的原因（命令面板中停用並說明，以快捷鍵觸發時以短暫通知說明）；可以執行時為 <see langword="null"/>。
    /// 我在事件中的角色要讀取原文才知道，不影響可用性：來賓與唯讀的事件在執行時說明原因。
    /// </summary>
    public string? UnavailableReason(CalendarEventAction action) => action switch
    {
        CalendarEventAction.New => CanEditEvents ? null : CalendarStrings.Get("Unavailable.ViewOnly"),
        CalendarEventAction.Edit => !CanEditEvents ? CalendarStrings.Get("Unavailable.ViewOnly")
            : _selected is null ? CalendarStrings.Get("Unavailable.SelectEvent")
            : null,
        CalendarEventAction.Delete => !CanDeleteEvents ? CalendarStrings.Get("Unavailable.ViewOnly") : SelectionReason(),
        CalendarEventAction.Move => !CanMoveEvents ? CalendarStrings.Get("Unavailable.ViewOnly") : SelectionReason(),
        CalendarEventAction.Undo => CanUndo ? null : CalendarStrings.Get("Undo.Nothing"),
        CalendarEventAction.Redo => CanRedo ? null : CalendarStrings.Get("Redo.Nothing"),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown calendar action."),
    };

    /// <summary>
    /// 我在事件中的角色（拖曳的游標與是否可以拖曳）：行事曆唯讀或不是自己的時直接是唯讀，否則讀取一次之後記住，直到行事曆的內容改變。
    /// 讀取失敗或事件已不存在時是唯讀。
    /// </summary>
    public Task<CalendarEventRole> GetRoleAsync(CalendarEventItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_roles.TryGetValue(item.Key, out Task<CalendarEventRole>? known))
        {
            return known;
        }

        Task<CalendarEventRole> role = _services.Editing is not { } editing
            || !_calendars.TryGetValue(item.Occurrence.Calendar, out CalendarInfo? calendar)
            || calendar.IsReadOnly
            || calendar.Ownership != CalendarOwnership.Mine
                ? Task.FromResult(CalendarEventRole.ReadOnly)
                : LoadRoleAsync(editing, item.Occurrence);
        _roles[item.Key] = role;
        return role;
    }

    /// <summary>已經知道的角色；還沒讀取或讀取中時為 <see langword="null"/>。</summary>
    public CalendarEventRole? KnownRole(CalendarEventItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _roles.TryGetValue(item.Key, out Task<CalendarEventRole>? role) && role.IsCompletedSuccessfully ? role.Result : null;
    }

    /// <summary>
    /// 移動或調整事件（拖曳放下、鍵盤）：只有主辦人可以；重複的事件詢問範圍（取消時不改變）。排入之後重新查詢並以短暫通知說明，
    /// 帶「復原」。傳回是否已排入；其他情形事件留在原位並說明原因。
    /// </summary>
    public Task<bool> MoveAsync(CalendarEventItemViewModel item, CalendarMoveTimes times)
    {
        ArgumentNullException.ThrowIfNull(item);
        Task<bool> moving = RunChangeAsync(() => MoveCoreAsync(item, times));
        CurrentChange = moving;
        return moving;
    }

    /// <summary>鍵盤的移動與調整（Alt 加方向鍵、Alt 加 Shift 加上下方向鍵）作用在選取的事件。</summary>
    public Task<bool> MoveSelectedAsync(CalendarKeyMove move)
    {
        if (_selected is not { } item || _services.TimeZones is not { } zones)
        {
            return Task.FromResult(false);
        }

        if (CalendarMoves.ForKey(item.Occurrence, move, zones) is not { } times)
        {
            _services.ShowNotice?.Invoke(CalendarStrings.Get(move is CalendarKeyMove.Earlier or CalendarKeyMove.Later ? "Move.AllDayByDay" : "Move.TooShort"));
            return Task.FromResult(false);
        }

        return MoveByKeyAsync(item, times);
    }

    /// <summary>
    /// 以鍵盤移動之後，選取的事件可能換到另一天的元素（原本有焦點的元素收起來）：外殼把焦點移回選取的事件，下一個按鍵仍作用在它。
    /// </summary>
    public event EventHandler? SelectionFocusRequested;

    private async Task<bool> MoveByKeyAsync(CalendarEventItemViewModel item, CalendarMoveTimes times)
    {
        bool moved = await MoveAsync(item, times);
        if (moved)
        {
            SelectionFocusRequested?.Invoke(this, EventArgs.Empty);
        }

        return moved;
    }

    /// <summary>
    /// 刪除事件（沒有指定時是選取的事件）：主辦人的重複事件詢問範圍，不重複的事件確認（有來賓時說明來賓會收到取消）；
    /// 來賓確認之後從我的行事曆移除整個事件；唯讀的事件說明原因。傳回是否已排入。
    /// </summary>
    public Task<bool> DeleteAsync(CalendarEventItemViewModel? item = null)
    {
        if ((item ?? _selected) is not { } target)
        {
            return Task.FromResult(false);
        }

        Task<bool> deleting = RunChangeAsync(() => DeleteCoreAsync(target));
        CurrentChange = deleting;
        return deleting;
    }

    /// <summary>復原行事曆最近的一個動作（工作區是行事曆時的 <c>edit.undo</c>）。</summary>
    public Task UndoAsync()
    {
        Task undoing = UndoCoreAsync(undo => undo.UndoAsync(null, _cancellation), "Toast.Undone", "Undo.Nothing", "Undo.NotApplied");
        CurrentChange = undoing;
        return undoing;
    }

    /// <summary>重做行事曆最近的一個復原。</summary>
    public Task RedoAsync()
    {
        Task redoing = UndoCoreAsync(undo => undo.RedoAsync(_cancellation), "Toast.Redone", "Redo.Nothing", "Redo.NotApplied");
        CurrentChange = redoing;
        return redoing;
    }

    /// <summary>從時間格的框選或按兩下建立事件：以那段時間開啟新事件的編輯器（全天列與月的格子是全天事件）。</summary>
    public Task<bool> NewEventInRangeAsync(CalendarDropPoint from, CalendarDropPoint to)
    {
        if (_services.TimeZones is not { } zones)
        {
            return NewEventAsync();
        }

        CalendarMoveTimes times = CalendarMoves.ForSelection(from, to, zones);
        return NewEventAsync(times.Start, times.End);
    }

    /// <summary>
    /// 快捷鍵的「新增事件」：在目前檢視所在的日子建立。那一天是今天時以預設的時間（目前時間之後的下一個半小時），
    /// 否則是那一天上午 9 點起的一小時。
    /// </summary>
    public Task<bool> NewEventAtSelectionAsync()
    {
        if (_anchor == Today || _services.TimeZones is not { } zones)
        {
            return NewEventAsync();
        }

        DateTimeOffset start = zones.ToInstant(_anchor.ToDateTime(new TimeOnly(9, 0)), zones.LocalZoneId);
        return NewEventAsync(CalendarTime.At(start), CalendarTime.At(start.AddHours(1)));
    }

    /// <summary>F2：編輯選取的事件；編輯器已經在編輯它時不做任何事。</summary>
    public Task<bool> EditSelectedAsync() =>
        _selected is { } item && _editor?.Event is { } editing && editing.Resource == item.Occurrence.Resource && editing.Occurrence == item.Occurrence.RecurrenceId
            ? Task.FromResult(true)
            : EditAsync();

    /// <summary>拖曳中與框選中的時間提示。</summary>
    public string DescribeTimes(CalendarMoveTimes times) =>
        _services.TimeZones is { } zones ? CalendarMoves.Describe(times, zones, System.Globalization.CultureInfo.CurrentCulture) : string.Empty;

    /// <summary>
    /// 拖曳事件就要開始（指標已移動超過拖曳的距離）：編輯器開著時不拖曳，與鍵盤的移動相同（編輯器中可能有還沒儲存的修改，
    /// 拖曳會讓兩者衝突），以短暫通知說明原因並傳回 <see langword="false"/>。
    /// </summary>
    public bool TryBeginDrag()
    {
        if (_editor is null)
        {
            return true;
        }

        _services.ShowNotice?.Invoke(CalendarStrings.Get("Unavailable.EditorOpen"));
        return false;
    }

    /// <summary>拖曳中的時間（本機的牆上時間），供預覽的位置；沒有時區的換算時為 <see langword="null"/>。</summary>
    public (DateTime Start, DateTime End)? LocalWallOf(CalendarMoveTimes times) =>
        _services.TimeZones is { } zones ? CalendarMoves.LocalWall(times, zones) : null;

    /// <summary>框選中的範圍（從時間格建立事件）；沒有時區的換算時為 <see langword="null"/>。</summary>
    public CalendarMoveTimes? SelectionTimes(CalendarDropPoint from, CalendarDropPoint to) =>
        _services.TimeZones is { } zones ? CalendarMoves.ForSelection(from, to, zones) : null;

    /// <summary>拖曳中（或放下之前）的時間：拖曳的那一次發生放在 <paramref name="drop"/> 的結果。</summary>
    public CalendarMoveTimes? DragTimes(CalendarEventItemViewModel item, CalendarDragKind kind, CalendarDropPoint grab, CalendarDropPoint drop, bool fine)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _services.TimeZones is { } zones ? CalendarMoves.ForDrag(item.Occurrence, kind, grab, drop, fine, zones) : null;
    }

    private string? SelectionReason() =>
        _selected is null ? CalendarStrings.Get("Unavailable.SelectEvent")
        : _editor is not null ? CalendarStrings.Get("Unavailable.EditorOpen")
        : _isChanging ? CalendarStrings.Get("Unavailable.Busy")
        : null;

    private async Task<CalendarEventRole> LoadRoleAsync(ICalendarEditing editing, CalendarOccurrence occurrence)
    {
        try
        {
            EditableCalendarEvent? target = await editing.LoadAsync(occurrence.Resource, occurrence.RecurrenceId, _cancellation);
            return target?.Role ?? CalendarEventRole.ReadOnly;
        }
        catch (OperationCanceledException)
        {
            return CalendarEventRole.ReadOnly;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _services.ReportFailure?.Invoke(exception);
            return CalendarEventRole.ReadOnly;
        }
    }

    /// <summary>一次只進行一個修改（範圍的詢問與送出期間，其他的移動與刪除說明原因）；非預期的失敗記錄並說明。</summary>
    private async Task<bool> RunChangeAsync(Func<Task<bool>> change)
    {
        if (_isChanging)
        {
            _services.ShowNotice?.Invoke(CalendarStrings.Get("Unavailable.Busy"));
            return false;
        }

        _isChanging = true;
        try
        {
            return await change();
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _services.ReportFailure?.Invoke(exception);
            _services.ShowNotice?.Invoke(CalendarStrings.Get("Change.Failed"));
            return false;
        }
        finally
        {
            _isChanging = false;
        }
    }

    private async Task<bool> MoveCoreAsync(CalendarEventItemViewModel item, CalendarMoveTimes times)
    {
        if (_services.Editing is not { } editing || _services.TimeZones is not { } zones)
        {
            return false;
        }

        CalendarOccurrence occurrence = item.Occurrence;
        EditableCalendarEvent? target = await editing.LoadAsync(occurrence.Resource, occurrence.RecurrenceId, _cancellation);
        if (target is null)
        {
            _services.ShowNotice?.Invoke(CalendarStrings.Get("Move.NotFound"));
            return false;
        }

        _roles[item.Key] = Task.FromResult(target.Role);
        if (target.Role != CalendarEventRole.Organizer)
        {
            _services.ShowNotice?.Invoke(CalendarStrings.Get(target.Role == CalendarEventRole.Guest ? "Move.Guest" : "Edit.ReadOnly"));
            return false;
        }

        CalendarEventFields seen = target.Fields;
        CalendarEventFields changed = CalendarMoves.Apply(seen, times, zones, target.AlarmsEditable);
        if (CalendarMoves.SameTimes(seen, changed))
        {
            return false;
        }

        CalendarEditScope scope = CalendarEditScope.AllOccurrences;
        if (target.IsRecurring)
        {
            CalendarScopeChoice choice = CalendarScopeChoices.ForSave(target, ruleChanged: false, CalendarMoves.DateChanged(seen, changed, zones), timeChanged: true);
            if (choice.Options.Count == 0)
            {
                _services.ShowNotice?.Invoke(choice.Reason ?? CalendarStrings.Get("Change.Failed"));
                return false;
            }

            if (await ScopePrompt.AskAsync(
                CalendarEditingStrings.Get("Scope.SaveTitle"),
                choice,
                CalendarStrings.Get("Move.Confirm"),
                seen.Guests.Count > 0 && !target.ServerSendsInvitations ? CalendarStrings.Get("Move.GuestsUpdate") : null) is not { } chosen)
            {
                return false;
            }

            scope = chosen;
        }

        CalendarEventEditResult result = await editing.UpdateAsync(new CalendarUpdateRequest(target.Resource, target.Occurrence, scope, seen, changed), _cancellation);
        return await FinishAsync(result, CalendarStrings.Format("Toast.Moved", item.Title), "Move.NotApplied");
    }

    private async Task<bool> DeleteCoreAsync(CalendarEventItemViewModel item)
    {
        if (_services.Editing is not { } editing || _services.Confirmations is not { } confirmations)
        {
            return false;
        }

        CalendarOccurrence occurrence = item.Occurrence;
        EditableCalendarEvent? target = await editing.LoadAsync(occurrence.Resource, occurrence.RecurrenceId, _cancellation);
        if (target is null)
        {
            _services.ShowNotice?.Invoke(CalendarStrings.Get("Move.NotFound"));
            return false;
        }

        _roles[item.Key] = Task.FromResult(target.Role);
        bool guest = target.Role == CalendarEventRole.Guest;
        bool hasGuests = target.Role == CalendarEventRole.Organizer && target.Fields.Guests.Count > 0;
        CalendarEditScope scope = CalendarEditScope.AllOccurrences;
        if (target.Role == CalendarEventRole.ReadOnly)
        {
            _services.ShowNotice?.Invoke(CalendarStrings.Get("Edit.ReadOnly"));
            return false;
        }

        if (guest)
        {
            if (!await ConfirmAsync(confirmations, "Remove.Title", "Remove.Message", "Remove.Primary"))
            {
                return false;
            }
        }
        else if (target.IsRecurring)
        {
            if (await ScopePrompt.AskAsync(
                CalendarEditingStrings.Get("Scope.DeleteTitle"),
                CalendarScopeChoices.ForDelete(target),
                CalendarEditingStrings.Get("Action.Delete"),
                hasGuests ? CalendarEditingStrings.Get("Scope.GuestsCancel") : null,
                isDestructive: true) is not { } chosen)
            {
                return false;
            }

            scope = chosen;
        }
        else if (!await ConfirmAsync(confirmations, "Delete.Title", hasGuests ? "Delete.MessageGuests" : "Delete.Message", "Delete.Primary"))
        {
            return false;
        }

        CalendarEventEditResult result = await editing.DeleteAsync(new CalendarDeleteRequest(target.Resource, target.Occurrence, scope, target.Fields), _cancellation);
        return await FinishAsync(result, CalendarStrings.Format(guest ? "Toast.Removed" : "Toast.Deleted", item.Title), "Delete.NotApplied");
    }

    private static async Task<bool> ConfirmAsync(ConfirmationService confirmations, string title, string message, string primary)
    {
        ConfirmationResult answer = await confirmations.ConfirmAsync(new ConfirmationRequest(
            CalendarEditingStrings.Get(title),
            CalendarEditingStrings.Get(message),
            CalendarEditingStrings.Get(primary))
        {
            IsDestructive = true,
        });
        return answer.Choice == ConfirmationChoice.Primary;
    }

    /// <summary>排入時重新查詢並以帶「復原」的短暫通知說明；其他結果說明原因（畫面沒有改變，事件留在原位）。</summary>
    private async Task<bool> FinishAsync(CalendarEventEditResult result, string done, string notAppliedKey)
    {
        switch (result.Outcome)
        {
            case CalendarEditOutcome.Queued:
                ShowUndoable(done, result.UndoEntry);
                await ReloadAndWaitAsync();
                return true;
            case CalendarEditOutcome.NoChange:
                return false;
            default:
                _services.ShowNotice?.Invoke(CalendarStrings.Format(notAppliedKey, DescribeOutcome(result.Outcome)));
                return false;
        }
    }

    private async Task UndoCoreAsync(Func<ICalendarUndo, Task<CalendarEventEditResult?>> run, string doneKey, string nothingKey, string notAppliedKey)
    {
        if (_services.Undo is not { } undo)
        {
            _services.ShowNotice?.Invoke(CalendarStrings.Get(nothingKey));
            return;
        }

        try
        {
            CalendarEventEditResult? result = await run(undo);
            if (result is null)
            {
                _services.ShowNotice?.Invoke(CalendarStrings.Get(nothingKey));
                return;
            }

            if (result.Outcome == CalendarEditOutcome.Queued)
            {
                _services.ShowNotice?.Invoke(CalendarStrings.Get(doneKey));
                await ReloadAndWaitAsync();
            }
            else if (result.Outcome != CalendarEditOutcome.NoChange)
            {
                _services.ShowNotice?.Invoke(CalendarStrings.Format(notAppliedKey, DescribeOutcome(result.Outcome)));
            }
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _services.ReportFailure?.Invoke(exception);
            _services.ShowNotice?.Invoke(CalendarStrings.Get("Change.Failed"));
        }
    }

    /// <summary>
    /// 動作之後的短暫通知：有復原堆疊的項目而且可以顯示動作時帶「復原」（只復原這個項目；它已不在堆疊中時說明沒有可以復原的動作）。
    /// </summary>
    private void ShowUndoable(string message, long? entry)
    {
        if (entry is { } id && _services.Undo is { } undo && _services.ShowToast is { } show)
        {
            show(new Toast(message, new FeedbackAction(
                CalendarStrings.Get("Toast.Undo"),
                () => UndoCoreAsync(stack => stack.UndoAsync(id, _cancellation), "Toast.Undone", "Undo.Nothing", "Undo.NotApplied"),
                exception => _services.ReportFailure?.Invoke(exception))));
            return;
        }

        _services.ShowNotice?.Invoke(message);
    }

    /// <summary>編輯器儲存或刪除之後：結果有復原堆疊的項目時，以帶「復原」的短暫通知取代編輯器的說明。</summary>
    private void OnEditorSaved(object? sender, CalendarEventSavedEventArgs e)
    {
        if (sender is not CalendarEventEditorViewModel editor || e.Result.UndoEntry is null || _services.ShowToast is null)
        {
            return;
        }

        string title = string.IsNullOrWhiteSpace(editor.Summary) ? CalendarStrings.Get("Event.Untitled") : editor.Summary.Trim();
        string key = e.Deleted ? (editor.IsGuest ? "Toast.Removed" : "Toast.Deleted") : editor.IsNew ? "Toast.Created" : "Toast.Saved";
        ShowUndoable(CalendarStrings.Format(key, title), e.Result.UndoEntry);
    }

    /// <summary>重新查詢目前的期間並等它完成（排入的修改已更新本機的顯示）。</summary>
    private async Task ReloadAndWaitAsync()
    {
        Reload();
        await CurrentLoad;
    }

    private static string DescribeOutcome(CalendarEditOutcome outcome) =>
        outcome == CalendarEditOutcome.EventNotFound ? CalendarStrings.Get("Move.Changed") : CalendarEventEditorViewModel.DescribeOutcome(outcome);
}
