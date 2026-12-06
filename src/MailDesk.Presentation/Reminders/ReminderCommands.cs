using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Operations;

namespace MailDesk.Presentation.Reminders;

/// <summary>
/// 提醒的命令：<c>mail.setReminder</c> 開啟選擇器，<c>mail.cancelReminder</c> 刪除提醒，<c>mail.markReminderSeen</c> 只清除
/// 已觸發的提醒的需要處理與排序——取消提醒與已看過是兩個不同的動作。三者都只改本機狀態，完成之後以短暫通知說明。
/// 命令列、右鍵選單、命令面板與閱讀區的通知都經過這裡。
/// </summary>
/// <remarks>
/// <para>
/// 三個命令都是郵件操作（沒有帳號或以範例資料啟動時不可用）。取消提醒要求作用對象中有已知的有效提醒，已看過要求有已知
/// 已觸發而未看過的提醒，兩者都以 <see cref="ReminderBoard"/> 判斷。設定提醒在執行時才確認最後一封是自己寄出的。
/// </para>
/// <para>只能在介面執行緒上呼叫。寫入失敗時例外交給建立時指定的失敗處理。</para>
/// </remarks>
public sealed class ReminderCommands
{
    private readonly IReminderService _service;
    private readonly ToastService _toasts;
    private readonly TimeProvider _time;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = ReminderStrings.Table;

    /// <param name="service">提醒的服務。</param>
    /// <param name="board">介面所知的有效提醒；可用性依它判斷。</param>
    /// <param name="toasts">短暫通知。</param>
    /// <param name="presenter">把選擇器放到畫面上的一方。</param>
    /// <param name="time">現在的時間與本機時區（期限與通知中的時間）。</param>
    /// <param name="onFailure">寫入失敗時呼叫；通知不是錯誤的唯一入口，由呼叫端決定怎麼回報。</param>
    public ReminderCommands(
        IReminderService service,
        ReminderBoard board,
        ToastService toasts,
        IOverlayPresenter presenter,
        TimeProvider time,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(presenter);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(onFailure);
        _service = service;
        Board = board;
        _toasts = toasts;
        _time = time;
        _onFailure = onFailure;
        Picker = new ReminderPickerViewModel(presenter, time);
    }

    /// <summary>命令的可用性可能已經改變（已知的提醒改變了），介面要重新取得它；在介面執行緒上引發。</summary>
    public event EventHandler? Changed
    {
        add => Board.Changed += value;
        remove => Board.Changed -= value;
    }

    /// <summary>介面所知的有效提醒。</summary>
    public ReminderBoard Board { get; }

    /// <summary>設定提醒的選擇器。</summary>
    public ReminderPickerViewModel Picker { get; }

    /// <summary>把三個命令的執行者綁到登錄表。</summary>
    public void Bind(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.SetReminder, target => OpenPicker(MailCommandActions.ThreadsOf(target!)));
        registry.Bind(CommandIds.CancelReminder, target => Observe(CancelAsync(MailCommandActions.ThreadsOf(target!))));
        registry.Bind(CommandIds.MarkReminderSeen, target => Observe(MarkSeenAsync(MailCommandActions.ThreadsOf(target!))));
    }

    /// <summary>命令此刻的額外不可用原因；可用或不是提醒的命令時為 <see langword="null"/>。</summary>
    public string? FindUnavailableReason(string commandId, CommandTarget? target)
    {
        if (target is null)
        {
            return null;
        }

        return commandId switch
        {
            CommandIds.CancelReminder => AnyActive(MailCommandActions.ThreadsOf(target)) ? null : _text["Unavailable.NoReminder"],
            CommandIds.MarkReminderSeen => AnyNeedsAttention(MailCommandActions.ThreadsOf(target)) ? null : _text["Unavailable.NotFired"],
            _ => null,
        };
    }

    /// <summary>右鍵選單是否放「取消提醒」：選取中有已知的有效提醒。</summary>
    public bool AnyActive(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        return threads.Any(thread => Board.Find(thread) is not null);
    }

    /// <summary>右鍵選單是否放「已看過」：選取中有已知已觸發而未看過的提醒。</summary>
    public bool AnyNeedsAttention(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        return threads.Any(thread => Board.Find(thread) is { NeedsAttention: true });
    }

    /// <summary>為一個討論串開啟選擇器；選定之後設定提醒。作用對象不是剛好一個討論串時不開啟。</summary>
    public void OpenPicker(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        if (threads is not [ThreadId thread])
        {
            return;
        }

        Picker.Open(request => Observe(SetAsync(thread, request.DueAfter(_time.GetUtcNow()))));
    }

    /// <summary>設定提醒並以短暫通知說明結果（含最後一封不是自己寄出的情形）。</summary>
    public async Task<ReminderSetStatus> SetAsync(ThreadId thread, DateTimeOffset dueAt)
    {
        ReminderSetStatus status = await _service.SetAsync(thread, dueAt, CancellationToken.None);
        _toasts.Show(new Toast(status switch
        {
            ReminderSetStatus.Set => _text.Format("Toast.Set", Format(dueAt)),
            ReminderSetStatus.NotFromMe => _text["Toast.NotFromMe"],
            _ => _text["Toast.NotFound"],
        }));
        return status;
    }

    /// <summary>取消提醒，以短暫通知說明；沒有任何改變時只說明沒有需要變更。</summary>
    public async Task<IReadOnlyList<ThreadId>> CancelAsync(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        if (threads.Count == 0)
        {
            return [];
        }

        IReadOnlyList<ThreadId> cancelled = await _service.CancelAsync(threads, CancellationToken.None);
        _toasts.Show(new Toast(cancelled.Count == 0 ? _text["Toast.NoChange"] : _text.Format("Toast.Cancelled", cancelled.Count)));
        return cancelled;
    }

    /// <summary>已看過，以短暫通知說明；沒有任何改變時只說明沒有需要變更。</summary>
    public async Task<IReadOnlyList<ThreadId>> MarkSeenAsync(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        if (threads.Count == 0)
        {
            return [];
        }

        IReadOnlyList<ThreadId> seen = await _service.MarkSeenAsync(threads, CancellationToken.None);
        _toasts.Show(new Toast(seen.Count == 0 ? _text["Toast.NoChange"] : _text.Format("Toast.Seen", seen.Count)));
        return seen;
    }

    private string Format(DateTimeOffset time) =>
        TimeZoneInfo.ConvertTime(time, _time.LocalTimeZone).DateTime.ToString("g", CultureInfo.CurrentCulture);

    private void Observe(Task work) => _ = ObserveAsync(work);

    private async Task ObserveAsync(Task work)
    {
        try
        {
            await work;
        }
#pragma warning disable CA1031 // 命令不得因為背景工作失敗而讓應用程式結束；失敗交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }
}
