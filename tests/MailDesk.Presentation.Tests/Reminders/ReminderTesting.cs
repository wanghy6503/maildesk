using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Reminders;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Operations;

namespace MailDesk.Presentation.Tests.Reminders;

/// <summary>
/// 記錄每一次呼叫的提醒服務：提醒保存在記憶體中，設定、取消、已看過與清除排序依真正的語意改變狀態並引發 <see cref="Changed"/>。
/// 設定時最後一封是不是自己寄出的由 <see cref="NotFromMe"/> 決定。
/// </summary>
internal sealed class FakeReminderService(TimeProvider time) : IReminderService
{
    private long _nextId;

    public event EventHandler<ReminderChangedEventArgs>? Changed;

    public Dictionary<ThreadId, ThreadReminder> Reminders { get; } = [];

    /// <summary>最後一封不是自己寄出的討論串：設定時傳回 <see cref="ReminderSetStatus.NotFromMe"/>。</summary>
    public HashSet<ThreadId> NotFromMe { get; } = [];

    public List<(ThreadId Thread, DateTimeOffset DueAt)> Set { get; } = [];

    public List<IReadOnlyList<ThreadId>> Cancelled { get; } = [];

    public List<IReadOnlyList<ThreadId>> Seen { get; } = [];

    public List<ThreadId> Cleared { get; } = [];

    public Task<ReminderSetStatus> SetAsync(ThreadId thread, DateTimeOffset dueAt, CancellationToken cancellationToken)
    {
        Set.Add((thread, dueAt));
        if (NotFromMe.Contains(thread))
        {
            return Task.FromResult(ReminderSetStatus.NotFromMe);
        }

        Reminders[thread] = Pending(thread, dueAt);
        Raise([thread]);
        return Task.FromResult(ReminderSetStatus.Set);
    }

    public Task<IReadOnlyList<ThreadId>> CancelAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        Cancelled.Add(threads);
        List<ThreadId> changed = [.. threads.Where(Reminders.Remove)];
        Raise(changed);
        return Task.FromResult<IReadOnlyList<ThreadId>>(changed);
    }

    public Task<IReadOnlyList<ThreadId>> MarkSeenAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        Seen.Add(threads);
        var changed = new List<ThreadId>();
        foreach (ThreadId thread in threads)
        {
            if (Reminders.GetValueOrDefault(thread) is { NeedsAttention: true } due)
            {
                Reminders[thread] = due with { IsSeen = true, OrderedAt = null };
                changed.Add(thread);
            }
        }

        Raise(changed);
        return Task.FromResult<IReadOnlyList<ThreadId>>(changed);
    }

    public Task<ThreadReminder?> GetAsync(ThreadId thread, CancellationToken cancellationToken) =>
        Task.FromResult(Reminders.GetValueOrDefault(thread));

    public Task<IReadOnlyList<ThreadReminder>> ListActiveAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ThreadReminder>>([.. Reminders.Values.OrderBy(r => r.DueAt)]);

    public Task ClearOrderAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        Cleared.Add(thread);
        if (Reminders.GetValueOrDefault(thread) is { OrderedAt: not null } ordered)
        {
            Reminders[thread] = ordered with { OrderedAt = null };
            Raise([thread]);
        }

        return Task.CompletedTask;
    }

    /// <summary>等待中的提醒。</summary>
    public ThreadReminder Pending(ThreadId thread, DateTimeOffset dueAt) =>
        new(new ReminderId(++_nextId), thread, Mail.Work, $"m{thread.Value}@example.com", dueAt, ReminderState.Pending, null, false, null);

    /// <summary>已觸發、未看過、還以觸發時刻排序的提醒（期限是一小時前）。</summary>
    public ThreadReminder Fired(ThreadId thread)
    {
        DateTimeOffset due = time.GetUtcNow().AddHours(-1);
        return new(new ReminderId(++_nextId), thread, Mail.Work, $"m{thread.Value}@example.com", due, ReminderState.Fired, due, false, due);
    }

    /// <summary>引發改變的通知（模擬背景的觸發或自動取消）。</summary>
    public void Raise(IReadOnlyList<ThreadId> threads)
    {
        if (threads.Count > 0)
        {
            Changed?.Invoke(this, new ReminderChangedEventArgs(threads));
        }
    }
}

/// <summary>郵件操作與提醒的可用性串在一起的工作脈絡，與外殼相同。</summary>
internal sealed class ReminderCommandContext(MailCommandAvailability availability, ReminderCommands reminders) : ICommandContext
{
    public MailAccountState AccountState { get; set; } = MailAccountState.Operable;

    public CommandTarget? Target { get; set; }

    public CommandTarget? GetTarget(CommandTargetKind kind) =>
        Target is { } target && (target.Kind == kind || (kind == CommandTargetKind.SingleConversation && target.Items.Count == 1))
            ? target with { Kind = kind }
            : null;

    public string? FindUnavailableReason(string commandId, CommandTarget? target) =>
        availability.FindUnavailableReason(commandId, target) ?? reminders.FindUnavailableReason(commandId, target);
}

/// <summary>接好的提醒介面：操作介面的測試環境加上假的提醒服務、已知提醒與需要處理、真正的命令綁定與選擇器。</summary>
internal sealed class ReminderHarness : IDisposable
{
    public ReminderHarness()
    {
        Operations = new OperationHarness();
        Service = new FakeReminderService(Time);
        Board = new ReminderBoard(Service, new InlineSynchronizationContext(), Operations.Failures.Add, Attention, thread =>
        {
            Shown.Add(thread);
            return Task.CompletedTask;
        });
        Commands = new ReminderCommands(Service, Board, Operations.Toasts, Operations.Overlays, Time, Operations.Failures.Add);
        Commands.Bind(Operations.Registry);
        Context = new ReminderCommandContext(Operations.Availability, Commands);
        Dispatcher = new CommandDispatcher(Operations.Registry, Context);
    }

    public FixedTimeProvider Time { get; } = new(FixedTimeProvider.Thursday);

    public OperationHarness Operations { get; }

    public FakeReminderService Service { get; }

    public AttentionService Attention { get; } = new();

    public List<ThreadId> Shown { get; } = [];

    public ReminderBoard Board { get; }

    public ReminderCommands Commands { get; }

    public ReminderCommandContext Context { get; }

    public CommandDispatcher Dispatcher { get; }

    public ReminderPickerViewModel Picker => Commands.Picker;

    public string? Message => Operations.Message;

    /// <summary>開始追蹤並等第一次讀取完成。</summary>
    public async Task StartAsync()
    {
        Board.Start();
        await Board.CurrentLoad;
    }

    public void Select(params long[] threads) =>
        Context.Target = new CommandTarget(CommandTargetKind.SelectedConversations, [.. threads.Select(id => (object)new ThreadId(id))]);

    public void Dispose()
    {
        Board.Dispose();
        Operations.Dispose();
    }
}
