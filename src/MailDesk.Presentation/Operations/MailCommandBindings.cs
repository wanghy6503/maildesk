using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Operations;

/// <summary>
/// 郵件操作與復原的命令執行者，同時讓清單跟上本機操作的結果（未讀篩選中留下被標為已讀的討論串）。
/// </summary>
/// <remarks>
/// <para>
/// 兩個選擇器由外殼以覆蓋介面提供：設定 <see cref="OpenMovePicker"/> 與 <see cref="OpenLabelPicker"/>
/// 之前，移動與標籤的命令不做任何事。逐封的命令在閱讀區沒有郵件取得焦點時，
/// 以 <see cref="ResolveLastMessage"/> 取得該討論串最後一封顯示的郵件。
/// </para>
/// <para>所有成員都必須在介面執行緒上呼叫。</para>
/// </remarks>
public sealed class MailCommandBindings : IDisposable
{
    private readonly MailOperationService _operations;
    private readonly ThreadListViewModel _list;
    private readonly Action<Exception> _onFailure;

    /// <param name="operations">執行動作與復原的服務。</param>
    /// <param name="list">討論串清單；切換類的動作依它目前的狀態送出明確的目標值。</param>
    /// <param name="onFailure">命令中的非同步工作失敗時呼叫。</param>
    public MailCommandBindings(MailOperationService operations, ThreadListViewModel list, Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(onFailure);
        _operations = operations;
        _list = list;
        _onFailure = onFailure;
        _operations.Completed += OnCompleted;
    }

    /// <summary>開啟移動選擇器；還沒接上時 <c>mail.move</c> 不做任何事。</summary>
    public Action<IReadOnlyList<ThreadId>>? OpenMovePicker { get; set; }

    /// <summary>開啟標籤選擇器；還沒接上時 <c>mail.label</c> 不做任何事。</summary>
    public Action<IReadOnlyList<ThreadId>>? OpenLabelPicker { get; set; }

    /// <summary>開啟稍後處理的時間選擇器；還沒接上時快速動作的稍後處理不做任何事（命令由稍後處理自己綁定）。</summary>
    public Action<IReadOnlyList<ThreadId>>? OpenSnoozePicker { get; set; }

    /// <summary>討論串中最後一封顯示的郵件；還沒接上時逐封的命令只在有郵件取得焦點時有作用。</summary>
    public Func<ThreadId, MessageId?>? ResolveLastMessage { get; set; }

    /// <summary>把郵件操作與復原綁到登錄表。</summary>
    public void Bind(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        BindThreads(registry, CommandIds.Archive, _ => MailActionKind.Archive);
        BindThreads(registry, CommandIds.Delete, _ => MailActionKind.Delete);
        BindThreads(registry, CommandIds.DeletePermanently, _ => MailActionKind.DeletePermanently);
        BindThreads(registry, CommandIds.MarkRead, _ => MailActionKind.MarkRead);
        BindThreads(registry, CommandIds.MarkUnread, _ => MailActionKind.MarkUnread);
        BindThreads(registry, CommandIds.ToggleStar, StarKind);
        BindThreads(registry, CommandIds.MarkJunk, _ => MailActionKind.MarkJunk);
        BindThreads(registry, CommandIds.MarkNotJunk, _ => MailActionKind.MarkNotJunk);
        BindThreads(registry, CommandIds.RemoveFromView, _ => MailActionKind.RemoveFromView);

        registry.Bind(CommandIds.Move, target => OpenMovePicker?.Invoke(MailCommandActions.ThreadsOf(target!)));
        registry.Bind(CommandIds.Label, target => OpenLabelPicker?.Invoke(MailCommandActions.ThreadsOf(target!)));

        BindMessage(registry, CommandIds.MessageMarkUnread, _ => MailActionKind.MarkUnread);
        BindMessage(registry, CommandIds.MessageDelete, _ => MailActionKind.Delete);
        BindMessage(registry, CommandIds.MessageToggleStar, StarKind);

        registry.Bind(CommandIds.Undo, _ => Run(_operations.UndoLatestAsync(CancellationToken.None)));
    }

    /// <summary>星號的切換：選取中有任何一個討論串沒有星號時全部加上星號，否則全部移除。</summary>
    public MailActionKind StarKind(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        return threads.Any(thread => _list.FindThread(thread) is { IsStarred: false })
            ? MailActionKind.Star
            : MailActionKind.Unstar;
    }

    /// <summary>依該列目前的狀態送出明確的值：未讀的標為已讀，已讀的標為未讀。</summary>
    public MailActionKind ReadKind(ThreadId thread) => ReadKind([thread]);

    /// <summary>
    /// 選取中有任何一個討論串未讀時是標為已讀，否則是標為未讀；右鍵選單依它只放其中一個命令。
    /// 不在已載入範圍內的討論串不影響結果。
    /// </summary>
    public MailActionKind ReadKind(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        return threads.Any(thread => _list.FindThread(thread) is { IsUnread: true })
            ? MailActionKind.MarkRead
            : MailActionKind.MarkUnread;
    }

    /// <summary>執行一個動作並觀察失敗；快速動作、右鍵選單與拖放都經由它執行。</summary>
    public void Run(MailAction action, IReadOnlyList<ThreadId> threads) =>
        Run(_operations.RunAsync(action, threads, CancellationToken.None));

    public void Dispose() => _operations.Completed -= OnCompleted;

    private void BindThreads(CommandRegistry registry, string commandId, Func<IReadOnlyList<ThreadId>, MailActionKind> kind) =>
        registry.Bind(commandId, target =>
        {
            IReadOnlyList<ThreadId> threads = MailCommandActions.ThreadsOf(target!);
            Run(new MailAction(kind(threads)), threads);
        });

    private void BindMessage(CommandRegistry registry, string commandId, Func<IReadOnlyList<ThreadId>, MailActionKind> kind) =>
        registry.Bind(commandId, target =>
        {
            var message = (MessageTarget)target!.Items[0];

            // 閱讀區沒有郵件取得焦點時，作用對象是該討論串最後一封顯示的郵件
            if ((message.Message ?? ResolveLastMessage?.Invoke(message.Thread)) is not { } id)
            {
                return;
            }

            Run(new MailAction(kind([message.Thread]), message: id), [message.Thread]);
        });

    // 本機標為已讀的討論串留在未讀篩選的清單中；其他動作讓它們照常離開
    private void OnCompleted(object? sender, MailOperationCompleted e)
    {
        if (e.Action == MailActionKind.MarkRead)
        {
            _list.RetainAsRead(e.Outcome.Changed);
        }
        else
        {
            _list.ReleaseRetained(e.Threads);
        }
    }

    private void Run(Task work) => _ = Observe(work);

    private async Task Observe(Task work)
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
