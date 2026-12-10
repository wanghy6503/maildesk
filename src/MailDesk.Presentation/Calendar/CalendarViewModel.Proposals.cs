using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Calendar;

namespace MailDesk.Presentation.Calendar;

/// <summary>詳情中來賓的「提議新時間」：讀出選取的事件（看到的值），交給提議新時間的入口（選擇時間並寄給主辦人）。</summary>
public sealed partial class CalendarViewModel
{
    private IAsyncRelayCommand? _proposeSelectedCommand;

    /// <summary>來賓可以從詳情提議新時間（有提議的入口與事件的編輯服務）。</summary>
    public bool CanProposeTimes => _services.ProposeNewTime is not null && _services.Editing is not null;

    /// <summary>詳情的「提議新時間」（只有來賓）。</summary>
    public IAsyncRelayCommand ProposeSelectedCommand => _proposeSelectedCommand ??= new AsyncRelayCommand(ProposeSelectedAsync, () => CanProposeTimes);

    /// <summary>選取的事件已不存在或我不是來賓時以短暫通知說明，不開啟時間的選擇。</summary>
    private async Task ProposeSelectedAsync()
    {
        if (_selected?.Occurrence is not { } occurrence || _services.Editing is not { } editing || _services.ProposeNewTime is not { } propose)
        {
            return;
        }

        EditableCalendarEvent? target = await editing.LoadAsync(occurrence.Resource, occurrence.RecurrenceId, _cancellation);
        if (target is not { Role: CalendarEventRole.Guest })
        {
            _services.ShowNotice?.Invoke(CalendarStrings.Get(target is null ? "Move.NotFound" : "Edit.ReadOnly"));
            return;
        }

        await propose(target);
    }
}
