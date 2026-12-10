using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Snooze;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Operations;

namespace MailDesk.Presentation.Tests.Snooze;

/// <summary>
/// 記錄每一次呼叫的稍後處理服務：狀態保存在記憶體中，稍後處理、取消與復原依真正的語意改變狀態並引發 <see cref="Changed"/>。
/// </summary>
internal sealed class FakeSnoozeService(TimeProvider time) : ISnoozeService
{
    public event EventHandler<SnoozeChangedEventArgs>? Changed;

    public Dictionary<ThreadId, ThreadSnooze> States { get; } = [];

    public List<(IReadOnlyList<ThreadId> Threads, DateTimeOffset WakeAt)> Snoozed { get; } = [];

    public List<IReadOnlyList<ThreadId>> Unsnoozed { get; } = [];

    public List<SnoozeChange> Undone { get; } = [];

    public List<ThreadId> Cleared { get; } = [];

    public bool WakesOnReply { get; private set; } = true;

    public void SetWakesOnReply(bool value) => WakesOnReply = value;

    public Task<SnoozeChange> SnoozeAsync(IReadOnlyList<ThreadId> threads, DateTimeOffset wakeAt, CancellationToken cancellationToken)
    {
        Snoozed.Add((threads, wakeAt));
        var changed = new List<ThreadId>();
        var restores = new List<SnoozeRestore>();
        foreach (ThreadId thread in threads)
        {
            ThreadSnooze? previous = States.GetValueOrDefault(thread);
            if (previous is { IsSnoozed: true } && previous.WakeAt == wakeAt)
            {
                continue;
            }

            States[thread] = Snooze(thread, wakeAt);
            changed.Add(thread);
            restores.Add(new SnoozeRestore(thread, previous));
        }

        Raise(changed);
        return Task.FromResult(new SnoozeChange(changed, restores));
    }

    public Task<SnoozeChange> UnsnoozeAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        Unsnoozed.Add(threads);
        var changed = new List<ThreadId>();
        var restores = new List<SnoozeRestore>();
        foreach (ThreadId thread in threads)
        {
            if (States.GetValueOrDefault(thread) is { IsSnoozed: true } previous)
            {
                States.Remove(thread);
                changed.Add(thread);
                restores.Add(new SnoozeRestore(thread, previous));
            }
        }

        Raise(changed);
        return Task.FromResult(new SnoozeChange(changed, restores));
    }

    public Task UndoAsync(SnoozeChange change, CancellationToken cancellationToken)
    {
        Undone.Add(change);
        foreach (SnoozeRestore restore in change.Restores)
        {
            if (restore.Previous is { } previous)
            {
                States[restore.Thread] = previous;
            }
            else
            {
                States.Remove(restore.Thread);
            }
        }

        Raise([.. change.Restores.Select(r => r.Thread)]);
        return Task.CompletedTask;
    }

    public Task<ThreadSnooze?> GetAsync(ThreadId thread, CancellationToken cancellationToken) =>
        Task.FromResult(States.GetValueOrDefault(thread));

    public Task ClearWakeOrderAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        Cleared.Add(thread);
        if (States.GetValueOrDefault(thread) is { OrderedAt: not null } woken)
        {
            States[thread] = woken with { OrderedAt = null };
            Raise([thread]);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ThreadSnooze>> ListLateWakesAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ThreadSnooze>>(
        [
            .. States.Values
                .Where(state => state is { State: SnoozeState.Woken, WakeReason: SnoozeWakeReason.Late, OrderedAt: not null })
                .OrderByDescending(state => state.WokenAt),
        ]);

    /// <summary>稍後處理中的紀錄。</summary>
    public ThreadSnooze Snooze(ThreadId thread, DateTimeOffset wakeAt) =>
        new(thread, Mail.Work, SnoozeState.Snoozed, wakeAt, time.GetUtcNow(), null, null, null);

    /// <summary>已喚回、還以喚回時刻排序的紀錄。</summary>
    public ThreadSnooze Woken(ThreadId thread, SnoozeWakeReason reason, DateTimeOffset wakeAt) =>
        new(thread, Mail.Work, SnoozeState.Woken, wakeAt, wakeAt.AddDays(-1), reason, time.GetUtcNow(), time.GetUtcNow());

    /// <summary>引發改變的通知（模擬背景的喚回）。</summary>
    public void Raise(IReadOnlyList<ThreadId> threads)
    {
        if (threads.Count > 0)
        {
            Changed?.Invoke(this, new SnoozeChangedEventArgs(threads));
        }
    }
}

/// <summary>郵件操作與稍後處理的可用性串在一起的工作脈絡，與外殼相同。</summary>
internal sealed class SnoozeCommandContext(MailCommandAvailability availability, SnoozeCommands snooze) : ICommandContext
{
    public MailAccountState AccountState { get; set; } = MailAccountState.Operable;

    public CommandTarget? Target { get; set; }

    public CommandTarget? GetTarget(CommandTargetKind kind) => Target?.Kind == kind ? Target : null;

    public string? FindUnavailableReason(string commandId, CommandTarget? target) =>
        availability.FindUnavailableReason(commandId, target) ?? snooze.FindUnavailableReason(commandId, target);
}

/// <summary>接好的稍後處理介面：操作介面的測試環境加上假的稍後處理服務、真正的命令綁定與時間選擇器。</summary>
internal sealed class SnoozeHarness : IDisposable
{
    public SnoozeHarness(MailboxView? view = null)
    {
        Operations = new OperationHarness(view);
        Service = new FakeSnoozeService(Time);
        Commands = new SnoozeCommands(Service, Operations.List, Operations.Toasts, Operations.Overlays, Time, Operations.Failures.Add);
        Commands.Bind(Operations.Registry, Operations.Bindings);
        Context = new SnoozeCommandContext(Operations.Availability, Commands);
        Dispatcher = new CommandDispatcher(Operations.Registry, Context);
    }

    public FixedTimeProvider Time { get; } = new(FixedTimeProvider.Thursday);

    public OperationHarness Operations { get; }

    public FakeSnoozeService Service { get; }

    public SnoozeCommands Commands { get; }

    public SnoozeCommandContext Context { get; }

    public CommandDispatcher Dispatcher { get; }

    public SnoozePickerViewModel Picker => Commands.Picker;

    public string? Message => Operations.Message;

    public void Select(params long[] threads) =>
        Context.Target = new CommandTarget(CommandTargetKind.SelectedConversations, [.. threads.Select(id => (object)new ThreadId(id))]);

    public void Dispose() => Operations.Dispose();
}
