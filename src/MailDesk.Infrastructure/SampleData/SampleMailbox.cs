using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Reading;

namespace MailDesk.Infrastructure.SampleData;

/// <summary>
/// 讀取介面的記憶體內實作，內容是固定種子產生的虛構郵件，供展示、截圖與測試使用。
/// 另外提供以程式新增、更新、移除討論串的方法，讓測試與展示可以觸發即時變動；
/// 變動以同步的方式在呼叫的執行緒上通知訂閱者。
/// </summary>
/// <remarks>
/// 範例郵件的 MIME 部分全部在記憶體中：內文與內嵌圖片視為已下載，附件視為尚未下載。
/// 沒有郵件資料庫，所以沒有按需下載；<see cref="IMessagePartContent.OpenAsync"/> 對尚未下載的部分回傳 <see langword="null"/>。
/// </remarks>
public sealed class SampleMailbox : IMailboxDirectory, IThreadListSource, IThreadReader, IMessageBodySource, IThreadContentWatcher, IMessagePartContent
{
    private readonly Lock _gate = new();
    private readonly IReadOnlyList<SampleAccount> _accounts;
    private readonly Dictionary<FolderId, SampleFolder> _folders;
    private readonly Dictionary<ThreadId, SampleThread> _threads;
    private readonly List<Query> _queries = [];
    private long _generation;
    private long _nextMessage;

    public SampleMailbox(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        SampleData data = SampleDataGenerator.Create(timeProvider.GetUtcNow(), timeProvider.LocalTimeZone);
        _accounts = data.Accounts;
        _folders = data.Accounts.SelectMany(a => a.Folders).ToDictionary(f => f.Id);
        _threads = data.Threads.ToDictionary(t => t.Summary.Id);
        _nextMessage = data.Threads.SelectMany(t => t.Messages).Max(m => m.Id.Value) + 1;
    }

    public event EventHandler? Changed;

    /// <summary>所有討論串的摘要，依清單順序排列。</summary>
    public IReadOnlyList<ThreadSummary> Threads
    {
        get
        {
            lock (_gate)
            {
                return [.. _threads.Values.Select(t => t.Summary).OrderBy(s => s, SortOrder.Instance)];
            }
        }
    }

    /// <summary>討論串所在的資料夾與標籤。</summary>
    public IReadOnlySet<FolderId> FoldersOf(ThreadId thread)
    {
        lock (_gate)
        {
            return _threads[thread].Folders;
        }
    }

    public ValueTask<MailboxDirectory> GetAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var accounts = _accounts
                .Select(account => new AccountFolders(account.Account, Children(account, parent: null)))
                .ToList();
            var crossAccount = new Dictionary<MailboxViewKind, FolderCounts>
            {
                [MailboxViewKind.UnifiedInbox] = Count(new MailboxView(MailboxViewKind.UnifiedInbox)),
                [MailboxViewKind.Starred] = Count(new MailboxView(MailboxViewKind.Starred)),
                [MailboxViewKind.Drafts] = Count(new MailboxView(MailboxViewKind.Drafts)),
                [MailboxViewKind.Sent] = Count(new MailboxView(MailboxViewKind.Sent)),
                [MailboxViewKind.AllMail] = Count(new MailboxView(MailboxViewKind.AllMail)),
            };
            return ValueTask.FromResult(new MailboxDirectory(accounts, crossAccount));
        }
    }

    public IThreadListQuery Open(MailboxView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        lock (_gate)
        {
            var query = new Query(this, view, ++_generation);
            _queries.Add(query);
            return query;
        }
    }

    public ValueTask<ThreadContent?> GetThreadAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return ValueTask.FromResult(_threads.TryGetValue(thread, out SampleThread? found)
                ? new ThreadContent(found.Summary.Id, found.Summary.Account, found.Summary.Subject, found.Messages)
                : null);
        }
    }

    public ValueTask<MessageBody?> GetBodyAsync(MessageId message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            foreach (SampleThread thread in _threads.Values)
            {
                if (thread.Bodies.TryGetValue(message, out MessageBody? body))
                {
                    return ValueTask.FromResult<MessageBody?>(body);
                }
            }

            return ValueTask.FromResult<MessageBody?>(null);
        }
    }

    /// <inheritdoc/>
    public ValueTask<BodyReadResult> ReadBodiesAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (FindContent(message) is not { } content)
            {
                return ValueTask.FromResult(new BodyReadResult(BodyReadState.NotFound, [], []));
            }

            IReadOnlyList<InlinePartInfo> inline =
            [
                .. content.Inline.Select(part => new InlinePartInfo(
                    part.Section,
                    part.ContentId,
                    part.ContentType,
                    part.Content.Length,
                    part.IsDownloaded)),
            ];
            IReadOnlyList<BodyText> bodies = content.State != BodyReadState.Available
                ? []
                :
                [
                    .. content.Bodies.Select(part => new BodyText(
                        part.Section,
                        part.ContentType == "text/html" ? BodyTextFormat.Html : BodyTextFormat.PlainText,
                        Encoding.UTF8.GetString(part.Content.Span))),
                ];
            return ValueTask.FromResult(new BodyReadResult(content.State, bodies, inline));
        }
    }

    /// <inheritdoc/>
    /// <remarks>範例資料沒有逐個討論串的變更追蹤：任何一次變動都通知每一個觀察者，呼叫端重新讀取即可。</remarks>
    public IDisposable Watch(ThreadId thread, Action changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        void Handler(object? sender, EventArgs e) => changed();
        Changed += Handler;
        return new Subscription(() => Changed -= Handler);
    }

    /// <inheritdoc/>
    public ValueTask<OpenedPart?> OpenAsync(MessageId message, string section, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(section);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (FindContent(message)?.Find(section) is not { IsDownloaded: true } part)
            {
                return ValueTask.FromResult<OpenedPart?>(null);
            }

            Stream content = new MemoryStream(part.Content.ToArray(), writable: false);
            return ValueTask.FromResult<OpenedPart?>(new OpenedPart(content, part.ContentType, part.Content.Length));
        }
    }

    /// <summary>新增一個討論串；郵件依摘要自動產生。</summary>
    /// <param name="thread">討論串的摘要；識別碼不得與既有的重複。</param>
    /// <param name="folders">所在的資料夾與標籤，必須屬於摘要的帳號。</param>
    public void AddThread(ThreadSummary thread, IEnumerable<FolderId> folders)
    {
        ArgumentNullException.ThrowIfNull(thread);
        ArgumentNullException.ThrowIfNull(folders);
        List<(Query, ThreadListChange)> changes;
        lock (_gate)
        {
            if (_threads.ContainsKey(thread.Id))
            {
                throw new ArgumentException($"Thread {thread.Id.Value} already exists.", nameof(thread));
            }

            SampleAccount account = _accounts.Single(a => a.Account.Id == thread.Account);
            HashSet<FolderId> placed = [.. folders];
            if (placed.Any(f => !account.Folders.Any(owned => owned.Id == f)))
            {
                throw new ArgumentException("Every folder must belong to the thread's account.", nameof(folders));
            }

            SampleMessages created = SampleDataGenerator.MessagesFor(thread, account.Self, _nextMessage);
            _nextMessage += created.Messages.Count;
            _threads[thread.Id] = new SampleThread(thread, placed, created.Messages, created.Bodies, created.Parts);
            changes = Recompute(removals: null);
        }

        Publish(changes);
    }

    /// <summary>更新一個討論串的摘要。清單依最後一封郵件的時間排列，改變時間就會改變順序。</summary>
    /// <remarks>更新後不再符合某個檢視（例如在「未讀」篩選中標為已讀）時，以「其他來源」的移除通知該檢視。</remarks>
    public void UpdateThread(ThreadId thread, Func<ThreadSummary, ThreadSummary> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        List<(Query, ThreadListChange)> changes;
        lock (_gate)
        {
            SampleThread current = _threads[thread];
            ThreadSummary updated = update(current.Summary);
            if (updated.Id != thread || updated.Account != current.Summary.Account)
            {
                throw new ArgumentException("The update cannot change the thread's identity or account.", nameof(update));
            }

            _threads[thread] = current with { Summary = updated };
            changes = Recompute(removals: null);
        }

        Publish(changes);
    }

    /// <summary>移除一個討論串，並指定移除的原因。</summary>
    public void RemoveThread(ThreadId thread, RemovalReason reason)
    {
        List<(Query, ThreadListChange)> changes;
        lock (_gate)
        {
            if (!_threads.Remove(thread))
            {
                throw new ArgumentException($"Thread {thread.Value} does not exist.", nameof(thread));
            }

            changes = Recompute(new Dictionary<ThreadId, RemovalReason> { [thread] = reason });
        }

        Publish(changes);
    }

    private void Publish(List<(Query Query, ThreadListChange Change)> changes)
    {
        foreach (var (query, change) in changes)
        {
            query.Raise(change);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<(Query, ThreadListChange)> Recompute(Dictionary<ThreadId, RemovalReason>? removals)
    {
        var changes = new List<(Query, ThreadListChange)>();
        foreach (Query query in _queries)
        {
            if (query.Recompute(Matching(query.View), removals) is { } change)
            {
                changes.Add((query, change));
            }
        }

        return changes;
    }

    private List<MailFolder> Children(SampleAccount account, FolderId? parent) =>
    [
        .. account.Folders
            .Where(folder => folder.Parent == parent)
            .Select(folder => new MailFolder(
                folder.Id,
                folder.Name,
                folder.Role,
                folder.IsLabel,
                Count(new MailboxView(folder.IsLabel ? MailboxViewKind.Label : MailboxViewKind.Folder, account.Account.Id, folder.Id)),
                Children(account, folder.Id))),
    ];

    private FolderCounts Count(MailboxView view)
    {
        List<ThreadSummary> matching = Matching(view);
        return new FolderCounts(matching.Count(s => s.IsUnread), matching.Count);
    }

    // 依檢視描述篩出討論串並排序；呼叫端必須持有鎖
    private List<ThreadSummary> Matching(MailboxView view) =>
    [
        .. _threads.Values
            .Where(thread => view.Account is null || thread.Summary.Account == view.Account)
            .Where(thread => InView(view, thread))
            .Select(thread => thread.Summary)
            .Where(summary => view.Filter switch
            {
                ThreadFilter.Unread => summary.IsUnread,
                ThreadFilter.Starred => summary.IsStarred,
                ThreadFilter.HasAttachments => summary.HasAttachments,
                _ => true,
            })
            .Where(summary => !view.IsSearch || MatchesSearch(summary, view.SearchText))
            .OrderBy(summary => summary, SortOrder.Instance),
    ];

    private bool InView(MailboxView view, SampleThread thread)
    {
        bool HasRole(FolderRole role) => thread.Folders.Any(f => _folders[f].Role == role);
        bool discarded = HasRole(FolderRole.Trash) || HasRole(FolderRole.Junk);
        return view.Kind switch
        {
            MailboxViewKind.UnifiedInbox => HasRole(FolderRole.Inbox),
            MailboxViewKind.Folder or MailboxViewKind.Label => thread.Folders.Contains(view.Folder!.Value),
            MailboxViewKind.Starred => thread.Summary.IsStarred && !discarded,
            MailboxViewKind.Drafts => thread.Summary.HasDraft,
            MailboxViewKind.Sent => HasRole(FolderRole.Sent),

            // 範例資料沒有稍後處理與提醒
            MailboxViewKind.Snoozed or MailboxViewKind.Reminders => false,
            _ => !discarded,
        };
    }

    // 正式的搜尋在之後以全文索引實作；這裡只對寄件者、主旨與摘要做不分大小寫的子字串比對
    private static bool MatchesSearch(ThreadSummary summary, string text) =>
        summary.Subject.Contains(text, StringComparison.OrdinalIgnoreCase)
        || (summary.Snippet?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false)
        || summary.Senders.Any(sender =>
            sender.Address.Contains(text, StringComparison.OrdinalIgnoreCase)
            || (sender.DisplayName?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false));

    private void Close(Query query)
    {
        lock (_gate)
        {
            _queries.Remove(query);
        }
    }

    // 呼叫端必須持有鎖
    private SampleMessageContent? FindContent(MessageId message)
    {
        foreach (SampleThread thread in _threads.Values)
        {
            if (thread.Parts.TryGetValue(message, out SampleMessageContent? content))
            {
                return content;
            }
        }

        return null;
    }

    /// <summary>取消訂閱時執行一次的動作。</summary>
    private sealed class Subscription(Action unsubscribe) : IDisposable
    {
        private Action? _unsubscribe = unsubscribe;

        public void Dispose()
        {
            Interlocked.Exchange(ref _unsubscribe, null)?.Invoke();
        }
    }

    /// <summary>清單的排序：最後一封郵件的時間由新到舊，時間相同時識別碼由大到小。</summary>
    private sealed class SortOrder : IComparer<ThreadSummary>
    {
        public static readonly SortOrder Instance = new();

        public int Compare(ThreadSummary? x, ThreadSummary? y)
        {
            ArgumentNullException.ThrowIfNull(x);
            ArgumentNullException.ThrowIfNull(y);
            int byTime = y.LastActivity.CompareTo(x.LastActivity);
            return byTime != 0 ? byTime : y.Id.Value.CompareTo(x.Id.Value);
        }
    }

    /// <summary>
    /// 一個檢視的即時查詢。已載入的範圍以最後載入之項目的排序鍵為界：
    /// 排在界線（含）之前的項目都屬於已載入的範圍，所以新進的郵件會出現在開頭，
    /// 而「載入更多」從界線之後繼續。已經載入到結尾時，範圍包含所有項目。
    /// </summary>
    private sealed class Query(SampleMailbox owner, MailboxView view, long generation) : IThreadListQuery
    {
        private List<ThreadSummary> _window = [];
        private ThreadSummary? _boundary;
        private bool _loaded;
        private bool _complete;
        private bool _hasMore;
        private bool _disposed;

        public event EventHandler<ThreadListChange>? Changed;

        public MailboxView View { get; } = view;

        public long Generation { get; } = generation;

        public ValueTask<ThreadListPage> LoadMoreAsync(int count, CancellationToken cancellationToken)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
            cancellationToken.ThrowIfCancellationRequested();
            lock (owner._gate)
            {
                List<ThreadSummary> all = owner.Matching(View);
                List<ThreadSummary> after = _boundary is null || !_loaded
                    ? all
                    : [.. all.Where(s => SortOrder.Instance.Compare(s, _boundary) > 0)];
                List<ThreadSummary> page = [.. after.Take(count)];
                if (page.Count > 0)
                {
                    _boundary = page[^1];
                }

                _loaded = true;
                _hasMore = after.Count > page.Count;
                _complete = !_hasMore;
                _window = Window(all);
                return ValueTask.FromResult(new ThreadListPage(Generation, page, _hasMore));
            }
        }

        public void Dispose()
        {
            _disposed = true;
            owner.Close(this);
        }

        internal void Raise(ThreadListChange change)
        {
            if (!_disposed)
            {
                Changed?.Invoke(this, change);
            }
        }

        // 呼叫端必須持有鎖；範圍內沒有任何改變時回傳 null
        internal ThreadListChange? Recompute(List<ThreadSummary> all, Dictionary<ThreadId, RemovalReason>? removals)
        {
            if (!_loaded)
            {
                return null;
            }

            List<ThreadSummary> window = Window(all);
            bool hasMore = !_complete && all.Count > window.Count;
            Dictionary<ThreadId, ThreadSummary> before = _window.ToDictionary(s => s.Id);
            HashSet<ThreadId> after = [.. window.Select(s => s.Id)];

            List<ThreadSummary> added = [.. window.Where(s => !before.ContainsKey(s.Id))];
            List<ThreadSummary> updated = [.. window.Where(s => before.TryGetValue(s.Id, out ThreadSummary? old) && old != s)];
            List<ThreadRemoval> removed =
            [
                .. _window
                    .Where(s => !after.Contains(s.Id))
                    .Select(s => new ThreadRemoval(
                        s.Id,
                        removals?.GetValueOrDefault(s.Id, RemovalReason.OtherSource) ?? RemovalReason.OtherSource)),
            ];
            bool reordered = !_window.Select(s => s.Id).SequenceEqual(window.Select(s => s.Id));
            if (added.Count == 0 && updated.Count == 0 && removed.Count == 0 && !reordered && hasMore == _hasMore)
            {
                return null;
            }

            _window = window;
            _hasMore = hasMore;
            return new ThreadListChange(Generation, [.. window.Select(s => s.Id)], added, updated, removed, hasMore);
        }

        private List<ThreadSummary> Window(List<ThreadSummary> all) =>
            _complete || _boundary is null
                ? (_complete ? all : [])
                : [.. all.Where(s => SortOrder.Instance.Compare(s, _boundary) <= 0)];
    }
}
