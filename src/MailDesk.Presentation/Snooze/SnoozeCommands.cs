using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Operations;

namespace MailDesk.Presentation.Snooze;

/// <summary>
/// 稍後處理的命令：<c>mail.snooze</c> 開啟時間選擇器，<c>mail.unsnooze</c> 取消稍後處理；兩者只改本機狀態，
/// 完成之後以短暫通知說明並提供「復原」。命令列、右鍵選單、快速動作、批次面板、命令面板與閱讀區的通知都經過這裡。
/// </summary>
/// <remarks>
/// <para>
/// 兩個命令都是郵件操作（沒有帳號或以範例資料啟動時不可用）。<c>mail.unsnooze</c> 另外要求作用對象中有已知稍後處理中的討論串：
/// 閱讀區正在顯示、而且讀到狀態的討論串以閱讀區的狀態為準，其他以清單列的喚回時間判斷。
/// </para>
/// <para>只能在介面執行緒上呼叫。寫入失敗時例外交給建立時指定的失敗處理。</para>
/// </remarks>
public sealed class SnoozeCommands
{
    private readonly ISnoozeService _service;
    private readonly ThreadListViewModel _list;
    private readonly ToastService _toasts;
    private readonly TimeProvider _time;
    private readonly Action<Exception> _onFailure;
    private readonly StringTable _text = SnoozeStrings.Table;
    private ThreadSnooze? _displayed;
    private ThreadId? _displayedThread;

    /// <param name="service">稍後處理的服務。</param>
    /// <param name="list">討論串清單；取消稍後處理的可用性依它的列判斷。</param>
    /// <param name="toasts">短暫通知。</param>
    /// <param name="presenter">把時間選擇器放到畫面上的一方。</param>
    /// <param name="time">現在的時間與本機時區（選擇器的選項與通知中的時間）。</param>
    /// <param name="onFailure">寫入或復原失敗時呼叫；通知不是錯誤的唯一入口，由呼叫端決定怎麼回報。</param>
    public SnoozeCommands(
        ISnoozeService service,
        ThreadListViewModel list,
        ToastService toasts,
        IOverlayPresenter presenter,
        TimeProvider time,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(presenter);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(onFailure);
        _service = service;
        _list = list;
        _toasts = toasts;
        _time = time;
        _onFailure = onFailure;
        Picker = new SnoozePickerViewModel(presenter, time, (threads, wakeAt) => Observe(SnoozeAsync(threads, wakeAt)));
    }

    /// <summary>命令的可用性可能已經改變（閱讀區讀到的稍後處理狀態改變），介面要重新取得它；在介面執行緒上引發。</summary>
    public event EventHandler? Changed;

    /// <summary>時間選擇器。</summary>
    public SnoozePickerViewModel Picker { get; }

    /// <summary>設定中「收到新回覆時提早喚回」的名稱。</summary>
    public static string WakeOnReplyLabel => SnoozeStrings.Table["Settings.WakeOnReply"];

    /// <summary>稍後處理只存在這台電腦的說明，供設定與導覽的補充說明使用。</summary>
    public static string LocalOnlyText => SnoozeStrings.Table["Nav.Help"];

    /// <summary>把兩個命令的執行者綁到登錄表；快速動作的稍後處理經由 <paramref name="mail"/> 開啟同一個選擇器。</summary>
    public void Bind(CommandRegistry registry, MailCommandBindings? mail)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.Snooze, target => Picker.Open(MailCommandActions.ThreadsOf(target!)));
        registry.Bind(CommandIds.Unsnooze, target => Observe(UnsnoozeAsync(MailCommandActions.ThreadsOf(target!))));
        if (mail is not null)
        {
            mail.OpenSnoozePicker = Picker.Open;
        }
    }

    /// <summary>命令此刻的額外不可用原因；可用或不是稍後處理的命令時為 <see langword="null"/>。</summary>
    public string? FindUnavailableReason(string commandId, CommandTarget? target)
    {
        if (commandId != CommandIds.Unsnooze || target is null)
        {
            return null;
        }

        return MailCommandActions.ThreadsOf(target).Any(IsKnownSnoozed) ? null : _text["Unavailable.NotSnoozed"];
    }

    /// <summary>討論串已知稍後處理中：閱讀區讀到的狀態優先，其次是清單列的喚回時間。</summary>
    public bool IsKnownSnoozed(ThreadId thread) =>
        thread == _displayedThread ? _displayed is { IsSnoozed: true } : _list.FindThread(thread)?.SnoozedUntil is not null;

    /// <summary>右鍵選單是否放「取消稍後處理」：選取中有已知稍後處理中的討論串。</summary>
    public bool AnyKnownSnoozed(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        return threads.Any(IsKnownSnoozed);
    }

    /// <summary>
    /// 稍後處理討論串到 <paramref name="wakeAt"/>，以短暫通知說明並提供復原；沒有任何改變時只說明沒有需要變更。
    /// </summary>
    public async Task<SnoozeChange?> SnoozeAsync(IReadOnlyList<ThreadId> threads, DateTimeOffset wakeAt)
    {
        ArgumentNullException.ThrowIfNull(threads);
        if (threads.Count == 0)
        {
            return null;
        }

        SnoozeChange change = await _service.SnoozeAsync(threads, wakeAt, CancellationToken.None);
        string time = TimeZoneInfo.ConvertTime(wakeAt, _time.LocalTimeZone).DateTime.ToString("g", CultureInfo.CurrentCulture);
        Show(change, _text.Format("Toast.Snoozed", change.Changed.Count, time));
        return change;
    }

    /// <summary>取消稍後處理，以短暫通知說明並提供復原；沒有任何改變時只說明沒有需要變更。</summary>
    public async Task<SnoozeChange?> UnsnoozeAsync(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        if (threads.Count == 0)
        {
            return null;
        }

        SnoozeChange change = await _service.UnsnoozeAsync(threads, CancellationToken.None);
        Show(change, _text.Format("Toast.Unsnoozed", change.Changed.Count));
        return change;
    }

    /// <summary>閱讀區讀到了顯示中的討論串的稍後處理狀態（沒有紀錄時為 <see langword="null"/>）。</summary>
    internal void SetDisplayed(ThreadId? thread, ThreadSnooze? snooze)
    {
        if (_displayedThread == thread && _displayed == snooze)
        {
            return;
        }

        _displayedThread = thread;
        _displayed = snooze;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Show(SnoozeChange change, string message)
    {
        if (change.Changed.Count == 0)
        {
            _toasts.Show(new Toast(_text["Toast.NoChange"]));
            return;
        }

        _toasts.Show(new Toast(message, new FeedbackAction(_text["Undo"], () => UndoAsync(change), _onFailure)));
    }

    private async Task UndoAsync(SnoozeChange change)
    {
        await _service.UndoAsync(change, CancellationToken.None);
        _toasts.Show(new Toast(_text["Toast.Undone"]));
    }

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
