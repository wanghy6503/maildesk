using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Calendar;

/// <summary>行事曆的命令綁定。</summary>
public static class CalendarCommands
{
    /// <summary>行事曆的編輯命令與它們的可用性所依的動作。</summary>
    private static readonly Dictionary<string, CalendarEventAction> Actions = new(StringComparer.Ordinal)
    {
        [CommandIds.CalendarNewEvent] = CalendarEventAction.New,
        [CommandIds.CalendarEditEvent] = CalendarEventAction.Edit,
        [CommandIds.CalendarDeleteEvent] = CalendarEventAction.Delete,
        [CommandIds.CalendarMoveEarlier] = CalendarEventAction.Move,
        [CommandIds.CalendarMoveLater] = CalendarEventAction.Move,
        [CommandIds.CalendarMovePreviousDay] = CalendarEventAction.Move,
        [CommandIds.CalendarMoveNextDay] = CalendarEventAction.Move,
        [CommandIds.CalendarEndEarlier] = CalendarEventAction.Move,
        [CommandIds.CalendarEndLater] = CalendarEventAction.Move,
        [CommandIds.Redo] = CalendarEventAction.Redo,
    };

    /// <summary>
    /// 綁定「前往行事曆」與行事曆作用域的命令（今天、上一段、下一段、四種檢視、重新整理、新增、編輯、刪除、移動與調整事件、重做）。
    /// 從命令面板執行時行事曆可能不在顯示，所以先切換到行事曆再執行。沒有行事曆（以範例資料啟動，沒有郵件資料庫）時以
    /// <paramref name="showUnavailableReason"/> 說明原因，命令仍有執行者。<c>edit.undo</c> 依工作區分派，在郵件的綁定之後以
    /// <see cref="BindUndo"/> 綁定。
    /// </summary>
    public static void Bind(CommandRegistry registry, CalendarViewModel? calendar, Action<string> showUnavailableReason)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(showUnavailableReason);
        registry.Bind(CommandIds.GoToCalendar, _ =>
        {
            if (calendar is null)
            {
                showUnavailableReason(CalendarStrings.Get("Unavailable"));
                return;
            }

            calendar.Open();
        });
        registry.Bind(CommandIds.CalendarToday, _ => Run(calendar => calendar.GoToday()));
        registry.Bind(CommandIds.CalendarPrevious, _ => Run(calendar => calendar.GoPrevious()));
        registry.Bind(CommandIds.CalendarNext, _ => Run(calendar => calendar.GoNext()));
        registry.Bind(CommandIds.CalendarViewDay, _ => Run(calendar => calendar.Mode = CalendarViewMode.Day));
        registry.Bind(CommandIds.CalendarViewWeek, _ => Run(calendar => calendar.Mode = CalendarViewMode.Week));
        registry.Bind(CommandIds.CalendarViewMonth, _ => Run(calendar => calendar.Mode = CalendarViewMode.Month));
        registry.Bind(CommandIds.CalendarViewAgenda, _ => Run(calendar => calendar.Mode = CalendarViewMode.Agenda));
        registry.Bind(CommandIds.CalendarRefresh, _ => Run(calendar => calendar.RefreshNow()));
        registry.Bind(CommandIds.CalendarNewEvent, _ => Run(calendar => calendar.NewEventAtSelectionAsync()));
        registry.Bind(CommandIds.CalendarEditEvent, _ => Run(calendar => calendar.EditSelectedAsync()));
        registry.Bind(CommandIds.CalendarDeleteEvent, _ => Run(calendar => calendar.DeleteAsync()));
        registry.Bind(CommandIds.CalendarMoveEarlier, _ => Run(calendar => calendar.MoveSelectedAsync(CalendarKeyMove.Earlier)));
        registry.Bind(CommandIds.CalendarMoveLater, _ => Run(calendar => calendar.MoveSelectedAsync(CalendarKeyMove.Later)));
        registry.Bind(CommandIds.CalendarMovePreviousDay, _ => Run(calendar => calendar.MoveSelectedAsync(CalendarKeyMove.PreviousDay)));
        registry.Bind(CommandIds.CalendarMoveNextDay, _ => Run(calendar => calendar.MoveSelectedAsync(CalendarKeyMove.NextDay)));
        registry.Bind(CommandIds.CalendarEndEarlier, _ => Run(calendar => calendar.MoveSelectedAsync(CalendarKeyMove.EndEarlier)));
        registry.Bind(CommandIds.CalendarEndLater, _ => Run(calendar => calendar.MoveSelectedAsync(CalendarKeyMove.EndLater)));
        registry.Bind(CommandIds.Redo, _ => Run(calendar => calendar.RedoAsync()));

        void Run(Action<CalendarViewModel> action)
        {
            if (calendar is null)
            {
                showUnavailableReason(CalendarStrings.Get("Unavailable"));
                return;
            }

            if (!calendar.IsCurrent)
            {
                calendar.Open();
            }

            action(calendar);
        }
    }

    /// <summary>
    /// 以依工作區分派的執行者取代 <c>edit.undo</c> 目前的執行者：工作區是行事曆時復原行事曆的最近一個動作，否則交給原本的執行者
    /// （郵件的復原，行為不變）。必須在郵件的綁定之後呼叫；沒有行事曆時不改變。
    /// </summary>
    public static void BindUndo(CommandRegistry registry, CalendarViewModel? calendar)
    {
        ArgumentNullException.ThrowIfNull(registry);
        if (calendar is null)
        {
            return;
        }

        Action<CommandTarget?>? mail = registry.FindExecutor(CommandIds.Undo);
        registry.Bind(CommandIds.Undo, target =>
        {
            if (calendar.IsCurrent)
            {
                _ = calendar.UndoAsync();
            }
            else
            {
                mail?.Invoke(target);
            }
        });
    }

    /// <summary>
    /// 行事曆決定可用性的命令：行事曆的編輯命令與重做一律由行事曆決定，<c>edit.undo</c> 在工作區是行事曆時由行事曆決定
    /// （否則交給郵件，傳回 <see langword="false"/>）。傳回 <see langword="true"/> 時 <paramref name="reason"/> 是不可用的原因，可用時為 <see langword="null"/>。
    /// 工作脈絡應該先問這裡再問郵件，郵件的「沒有可以復原的操作」才不會擋住行事曆的復原。
    /// </summary>
    public static bool TryFindUnavailableReason(CalendarViewModel? calendar, string commandId, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(commandId);
        reason = null;
        if (commandId == CommandIds.Undo)
        {
            if (calendar is not { IsCurrent: true })
            {
                return false;
            }

            reason = calendar.UnavailableReason(CalendarEventAction.Undo);
            return true;
        }

        if (!Actions.TryGetValue(commandId, out CalendarEventAction action))
        {
            return false;
        }

        reason = calendar is null ? CalendarStrings.Get(action == CalendarEventAction.Redo ? "Redo.CalendarOnly" : "Unavailable")
            : action == CalendarEventAction.Redo && !calendar.IsCurrent ? CalendarStrings.Get("Redo.CalendarOnly")
            : calendar.UnavailableReason(action);
        return true;
    }
}
