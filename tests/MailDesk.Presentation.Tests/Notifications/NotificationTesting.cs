using MailDesk.Core.Mailbox;
using MailDesk.Core.Notifications;
using MailDesk.Core.Operations;
using MailDesk.Core.Restore;
using MailDesk.Presentation.Notifications;

namespace MailDesk.Presentation.Tests.Notifications;

/// <summary>建立通知測試用的事實；每個參數都可以單獨改成不符合條件的值。</summary>
internal static class NotificationFacts
{
    public static readonly AccountId Account = new(7);

    public static readonly FolderId Inbox = new(70);

    public static NewMailFacts New(
        long message = 1,
        long thread = 100,
        AccountId? account = null,
        string accountName = "Me",
        bool inboxIsLabel = false,
        string senderName = "Alice",
        string senderAddress = "alice@example.com",
        string subject = "Subject",
        string? snippet = "Snippet",
        bool isUnread = true,
        bool isInInbox = true,
        bool isFromOwnIdentity = false,
        bool supportsArchive = true,
        bool isLocalArchive = false) =>
        new(
            new MessageId(message),
            new ThreadId(thread),
            account ?? Account,
            accountName,
            Inbox,
            inboxIsLabel,
            new EmailAddress(senderName.Length > 0 ? senderName : null, senderAddress),
            subject,
            snippet,
            isUnread,
            isInInbox,
            isFromOwnIdentity,
            supportsArchive,
            isLocalArchive);
}

/// <summary>把每段文字加上標記，用來確認轉換有被套用，以及套用在哪些文字上。</summary>
internal sealed class FakeNotificationTextConversion : INotificationTextConversion
{
    /// <summary>被要求轉換的文字，依先後。</summary>
    public List<string> Converted { get; } = [];

    /// <summary>轉換後加在文字前面的標記。</summary>
    public string Marker { get; set; } = "[轉]";

    public string Convert(AccountId account, string text)
    {
        Converted.Add(text);
        return Marker + text;
    }
}

/// <summary>記錄被要求顯示與移除的通知，不顯示任何真正的通知。</summary>
internal sealed class FakeNotificationPresenter : INotificationPresenter
{
    /// <summary>依顯示的順序記下每一則通知。</summary>
    public List<NewMailNotification> Shown { get; } = [];

    /// <summary>依移除的順序記下每一個識別字。</summary>
    public List<string> Removed { get; } = [];

    /// <summary>「移除全部」被呼叫的次數。</summary>
    public int RemovedAll { get; private set; }

    public bool AreNotificationsAllowed { get; set; } = true;

    public event EventHandler<NotificationActivatedEventArgs>? Activated;

    public void Show(NewMailNotification notification) => Shown.Add(notification);

    public void Remove(string tag) => Removed.Add(tag);

    public void RemoveAll() => RemovedAll++;

    /// <summary>模擬使用者按下通知或它的按鈕。</summary>
    public void Activate(string tag, string action) =>
        Activated?.Invoke(this, new NotificationActivatedEventArgs(tag, action));
}

/// <summary>由測試決定的 Windows 通知現況。</summary>
internal sealed class FakeNotificationSystemState : INotificationSystemState
{
    public bool AreNotificationsAllowed { get; set; } = true;

    /// <summary>開啟系統設定會不會成功。</summary>
    public bool CanOpenSystemSettings { get; set; } = true;

    /// <summary>系統設定被要求開啟的次數。</summary>
    public int Opened { get; private set; }

    public bool OpenSystemSettings()
    {
        Opened++;
        return CanOpenSystemSettings;
    }
}

/// <summary>記錄按通知之後的導覽。</summary>
internal sealed class RecordingNotificationNavigation : INotificationNavigation
{
    public List<(MailboxView Inbox, ThreadId Thread, bool InInbox)> Threads { get; } = [];

    public int UnifiedInboxes { get; private set; }

    public Task OpenThreadAsync(MailboxView inbox, ThreadId thread, bool inInbox, CancellationToken cancellationToken)
    {
        Threads.Add((inbox, thread, inInbox));
        return Task.CompletedTask;
    }

    public Task OpenUnifiedInboxAsync(CancellationToken cancellationToken)
    {
        UnifiedInboxes++;
        return Task.CompletedTask;
    }
}

/// <summary>由測試決定事實與事件的新到達來源。</summary>
internal sealed class FakeNewMailWatch : INewMailWatch
{
    /// <summary>目前的事實，以郵件識別碼為鍵；不在其中的郵件視為已經不存在。</summary>
    public Dictionary<MessageId, NewMailFacts> Facts { get; } = [];

    /// <summary>每次讀取的郵件，依先後。</summary>
    public List<IReadOnlyList<MessageId>> Reads { get; } = [];

    public event EventHandler<NewMailArrivedEventArgs>? Arrived;

    public event EventHandler? Changed;

    public void Add(params NewMailFacts[] facts)
    {
        foreach (NewMailFacts one in facts)
        {
            Facts[one.Message] = one;
        }
    }

    /// <summary>把這些郵件換成新的事實（例如被讀取或移出收件匣）。</summary>
    public void Update(params NewMailFacts[] facts) => Add(facts);

    /// <summary>郵件已經不存在（被刪除）。</summary>
    public void Forget(params NewMailFacts[] facts)
    {
        foreach (NewMailFacts one in facts)
        {
            Facts.Remove(one.Message);
        }
    }

    public void Arrive(params NewMailFacts[] facts)
    {
        Add(facts);
        Arrived?.Invoke(this, new NewMailArrivedEventArgs([.. facts.Select(one => one.Message)]));
    }

    public void Change() => Changed?.Invoke(this, EventArgs.Empty);

    public ValueTask<IReadOnlyList<NewMailFacts>> ReadAsync(IReadOnlyList<MessageId> messages, CancellationToken cancellationToken)
    {
        Reads.Add(messages);
        return ValueTask.FromResult<IReadOnlyList<NewMailFacts>>(
            [.. messages.Select(message => Facts.GetValueOrDefault(message)).OfType<NewMailFacts>()]);
    }
}

/// <summary>由測試決定是否暫停的還原後暫停。</summary>
internal sealed class FakeRestoreHold : IRestoreHold
{
    public RestoreHoldState State { get; set; } = RestoreHoldState.NotRestored;

    public bool IsHeld => State.IsHeld;

    public IDisposable Subscribe(Action<RestoreHoldState> handler) => new Subscription();

    public Task ReleaseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    private sealed class Subscription : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

/// <summary>記錄每次請求的郵件操作，不寫入任何東西。</summary>
internal sealed class RecordingMailOperations : IMailOperations
{
    public List<(MailAction Action, MailboxView View, IReadOnlyList<ThreadId> Threads, OperationSource Source)> Performed { get; } = [];

    /// <summary>要傳回的結果；為 <see langword="null"/> 時傳回可以復原的空結果。</summary>
    public OperationOutcome? Outcome { get; set; }

    public ValueTask<OperationOutcome> PerformAsync(
        MailAction action,
        MailboxView view,
        IReadOnlyList<ThreadId> threads,
        OperationSource source,
        CancellationToken cancellationToken)
    {
        Performed.Add((action, view, threads, source));
        return ValueTask.FromResult(Outcome ?? new OperationOutcome(1, [.. threads], [], [], CanUndo: true));
    }
}

/// <summary>記錄被加入復原堆疊的動作。</summary>
internal sealed class RecordingUndoHistory : IUndoHistory
{
    public List<(MailActionKind Action, OperationOutcome Outcome)> Pushed { get; } = [];

    public event EventHandler? Changed;

    public bool CanUndo => Pushed.Count > 0;

    public UndoEntry? Push(MailActionKind action, OperationOutcome outcome)
    {
        Pushed.Add((action, outcome));
        Changed?.Invoke(this, EventArgs.Empty);
        return outcome.CanUndo && outcome.Batch is { } batch ? new UndoEntry(batch, action, outcome.Changed.Count) : null;
    }

    public ValueTask<UndoOutcome?> UndoLatestAsync(CancellationToken cancellationToken) => ValueTask.FromResult<UndoOutcome?>(null);

    public ValueTask<UndoOutcome?> UndoAsync(long batch, CancellationToken cancellationToken) => ValueTask.FromResult<UndoOutcome?>(null);
}
