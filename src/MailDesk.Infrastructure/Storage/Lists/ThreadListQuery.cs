using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Lists;

/// <summary>
/// 一個檢視的即時查詢。已載入的範圍以界線（最後載入之項目的排序鍵）表示：排在界線之前與正在界線上的項目
/// 都屬於已載入的範圍，所以新進的討論串出現在開頭，而載入更多從界線之後繼續。
/// </summary>
/// <remarks>
/// <para>
/// 相關的變更集到達後，在最後一個之後 <see cref="Quiet"/>、最遲在第一個之後 <see cref="MaxDelay"/> 重新查詢界線以內的範圍，
/// 以識別碼比對前後的結果。變更集的處理常式在寫入者的執行緒上被呼叫，這裡只記錄與排程，不讀取資料庫。
/// </para>
/// <para>
/// 載入更多與重新查詢依序執行（同時只有一個持有 <see cref="_lane"/>），並且在釋放之前就交出結果：
/// 載入的結果與變動通知因此依發生的順序送達，呼叫端依序套用就與資料一致。代價是沒有同步內容的呼叫端，
/// 等待載入結果之後的接續動作會在交出結果的執行緒上直接執行，其中不得同步等待這個查詢之後的變動。
/// </para>
/// <para>
/// 已載入的範圍是空的時（第一次載入沒有任何項目），沒有界線可以保持；重新查詢改為重讀清單開頭的一頁，
/// 讓空的資料夾收到新信時直接出現。
/// </para>
/// <para>
/// 搜尋結果的檢視由衍生類別提供另一種讀取、相關判斷與額外的重新查詢時機；這個類別本身用於一般的檢視。
/// 建立之後呼叫 <see cref="Start"/> 才開始訂閱變更集。
/// </para>
/// </remarks>
internal partial class ThreadListQuery : IThreadListQuery
{
    /// <summary>最後一個相關變更集之後，等待這麼久沒有新的相關變更集才重新查詢。</summary>
    internal static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(50);

    /// <summary>第一個相關變更集之後最多等待這麼久，持續的變更也不會讓清單一直不更新。</summary>
    internal static readonly TimeSpan MaxDelay = TimeSpan.FromMilliseconds(200);

    private readonly IStorageReader _reader;
    private readonly IChangeSetFeed _changes;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly bool _resolvesByRole;
    private ITimer? _timer;
    private IDisposable? _subscription;

    // 以下只由 _lane 的持有者存取：與已經交給呼叫端的結果一致的已載入範圍
    private readonly SemaphoreSlim _lane = new(1, 1);
    private List<ThreadSummary> _items = [];
    private ThreadSortKey? _boundary;
    private bool _hasMore;
    private bool _loaded;
    private int _lastCount;

    // 以下受 _gate 保護：變更集的處理常式、計時器與依序執行的工作都會存取
    private readonly Lock _gate = new();
    private Dictionary<ThreadId, ChangeOrigin> _pending = [];
    private bool _debouncing;
    private long _firstPending;
    private bool _requeryStarting;
    private IReadOnlySet<long> _collections;
    private long _structureVersion;
    private long _collectionsVersion;
    private bool _disposed;

    // 引發事件與釋放互斥：釋放返回之後不會再引發。取得順序一律先 _raiseGate 再 _gate
    private readonly Lock _raiseGate = new();

    public ThreadListQuery(IStorageReader reader, IChangeSetFeed changes, TimeProvider timeProvider, ILogger logger, MailboxView view, long generation)
    {
        _reader = reader;
        _changes = changes;
        _time = timeProvider;
        _logger = logger;
        View = view;
        Generation = generation;
        _resolvesByRole = ThreadListReader.ResolvesByRole(view);

        // 資料夾與標籤的集合就是它自己；依角色解析的檢視在第一次讀取之前還不知道集合
        _collections = _resolvesByRole ? new HashSet<long>() : new HashSet<long> { view.Folder!.Value.Value };
        _collectionsVersion = _resolvesByRole ? -1 : 0;
    }

    public event EventHandler<ThreadListChange>? Changed;

    public MailboxView View { get; }

    public long Generation { get; }

    /// <summary>
    /// 台灣繁體顯示；在 <see cref="Start"/> 之前設定。有它而且功能開啟時，讀到的主旨與摘要在交給呼叫端之前（背景中）依帳號的有效模式轉換，
    /// 影響清單的設定改變時重新查詢已載入的範圍。功能關閉時不呼叫轉換，清單只有原文。
    /// </summary>
    internal IDisplayConversion? DisplayConversion { get; set; }

    /// <summary>
    /// 開始訂閱變更集；建立之後、交給呼叫端之前呼叫一次。在建構子之外訂閱，變更集的處理常式才不會在衍生類別建構完成之前被呼叫。
    /// </summary>
    internal virtual void Start()
    {
        _timer = _time.CreateTimer(static state => ((ThreadListQuery)state!).OnDebounceElapsed(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _subscription = _changes.Subscribe(OnChangeSet);
        if (DisplayConversion is { } conversion)
        {
            conversion.Changed += OnDisplayConversionChanged;
        }
    }

    public ValueTask<ThreadListPage> LoadMoreAsync(int count, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        // 結果在持有 _lane 時交出，之後的重新查詢才能保證在它之後送達；所以不讓接續動作改到其他執行緒排程
        var completion = new TaskCompletionSource<ThreadListPage>();
        _ = LoadMoreCoreAsync(count, completion, cancellationToken);
        return new ValueTask<ThreadListPage>(completion.Task);
    }

    /// <summary>
    /// 取消訂閱與排程；進行中的載入以取消結束，進行中的重新查詢結果被丟棄。
    /// 返回之後不再引發 <see cref="Changed"/>；處理常式因此不得同步等待正在釋放這個查詢的執行緒。
    /// </summary>
    public void Dispose()
    {
        lock (_raiseGate)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _pending.Clear();
            }
        }

        _subscription?.Dispose();
        _timer?.Dispose();
        if (DisplayConversion is { } conversion)
        {
            conversion.Changed -= OnDisplayConversionChanged;
        }

        OnDisposed();
    }

    /// <summary>讀取排在 <paramref name="after"/> 之後的最多 <paramref name="count"/> 個討論串；呼叫端持有 <see cref="_lane"/>。</summary>
    /// <param name="after">界線；第一次載入是 <see cref="ThreadSortKey.Top"/>。</param>
    /// <param name="count">最多的數量。</param>
    /// <param name="first">還沒有載入過任何範圍（第一次載入，或上次的第一次載入沒有完成）。</param>
    /// <param name="cancellationToken">載入的取消。</param>
    private protected virtual Task<ThreadListRead> ReadPageAsync(ThreadSortKey after, int count, bool first, CancellationToken cancellationToken) =>
        _reader.ReadAsync((connection, transaction) => ThreadListReader.ReadPage(connection, transaction, View, after, count), cancellationToken);

    /// <summary>
    /// 重新查詢已載入的範圍：有界線時讀取界線以內的所有討論串，沒有界線（已載入的範圍是空的）時讀取開頭的 <paramref name="count"/> 個。
    /// 呼叫端持有 <see cref="_lane"/>。
    /// </summary>
    private protected virtual Task<ThreadListRead> ReadRangeAsync(ThreadSortKey? boundary, int count) =>
        _reader.ReadAsync((connection, transaction) => boundary is { } key
            ? ThreadListReader.ReadRange(connection, transaction, View, key)
            : ThreadListReader.ReadPage(connection, transaction, View, ThreadSortKey.Top, count));

    /// <summary>釋放之後呼叫一次（已經不會再引發事件）。</summary>
    private protected virtual void OnDisposed()
    {
    }

    /// <summary>
    /// 排定一次重新查詢，與相關的變更集一樣去抖動；用於變更集以外的重新查詢時機。已釋放時不做任何事；
    /// 還沒有第一次載入時，排定的重新查詢不讀取資料。
    /// </summary>
    private protected void ScheduleRequery()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                Schedule();
            }
        }
    }

    /// <summary>還沒有釋放時引發事件；與 <see cref="Changed"/> 的引發互斥，釋放返回之後不會再引發。</summary>
    private protected void RaiseUnlessDisposed(Action raise)
    {
        lock (_raiseGate)
        {
            if (!_disposed)
            {
                raise();
            }
        }
    }

#pragma warning disable CA1031 // 讀取的任何失敗都交給呼叫端；這裡不能讓例外遺失在沒有人等待的工作中
    private async Task LoadMoreCoreAsync(int count, TaskCompletionSource<ThreadListPage> completion, CancellationToken cancellationToken)
    {
        try
        {
            await _lane.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            completion.TrySetCanceled(cancellationToken);
            return;
        }

        try
        {
            long version;
            lock (_gate)
            {
                if (_disposed)
                {
                    completion.TrySetCanceled(CancellationToken.None);
                    return;
                }

                version = _structureVersion;
            }

            ThreadSortKey after = _boundary ?? ThreadSortKey.Top;
            ThreadListRead read = ConvertForDisplay(await ReadPageAsync(after, count, first: !_loaded, cancellationToken).ConfigureAwait(false));
            lock (_gate)
            {
                if (_disposed)
                {
                    completion.TrySetCanceled(CancellationToken.None);
                    return;
                }

                Resolved(read.Collections, version);
            }

            // 沒有完成的讀取不改變已載入的範圍，之後的載入仍是第一次載入
            if (read.Incomplete)
            {
                completion.TrySetResult(new ThreadListPage(Generation, [], HasMore: false));
                return;
            }

            // 讀到的快照可能比上次重新查詢新：已在範圍內的討論串不重複交出，它們的變動由排定的重新查詢回報
            HashSet<ThreadId> present = [.. _items.Select(item => item.Id)];
            List<ThreadSummary> added = [.. read.Items.Where(item => !present.Contains(item.Id))];
            _items.AddRange(added);
            if (read.Items.Count > 0)
            {
                _boundary = ThreadSortKey.Of(read.Items[^1]);
            }

            _hasMore = read.HasMore;
            _loaded = true;
            _lastCount = count;
            completion.TrySetResult(new ThreadListPage(Generation, added, read.HasMore));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            completion.TrySetCanceled(cancellationToken);
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
        finally
        {
            _lane.Release();
        }
    }

    private async Task RequeryAsync()
    {
        await _lane.WaitAsync().ConfigureAwait(false);
        try
        {
            Dictionary<ThreadId, ChangeOrigin> merged;
            long version;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                // 從這裡開始到達的變更集屬於下一次重新查詢；這次的讀取在它們的處理常式之後才開始，一定看得到它們之前的提交
                merged = _pending;
                _pending = [];
                _debouncing = false;
                _requeryStarting = false;
                _timer!.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                version = _structureVersion;
            }

            // 還沒有第一次載入時沒有可以比對的範圍，第一次載入會讀到最新的資料
            if (!_loaded)
            {
                return;
            }

            ThreadListRead read = ConvertForDisplay(await ReadRangeAsync(_boundary, _lastCount).ConfigureAwait(false));

            ThreadListChange? change;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                Resolved(read.Collections, version);
                change = Compare(read, merged);
            }

            if (change is not null)
            {
                Raise(change);
            }
        }
        catch (Exception exception)
        {
            RequeryFailed(_logger, exception);
        }
        finally
        {
            _lane.Release();
        }
    }
#pragma warning restore CA1031

    /// <summary>
    /// 以識別碼比對前後的範圍；內容相同的不算更新，沒有任何差異時回傳 <see langword="null"/>。
    /// 呼叫端持有 <see cref="_lane"/> 與 <see cref="_gate"/>。
    /// </summary>
    private ThreadListChange? Compare(ThreadListRead read, Dictionary<ThreadId, ChangeOrigin> merged)
    {
        List<ThreadSummary> after = read.Items;
        Dictionary<ThreadId, ThreadSummary> before = _items.ToDictionary(item => item.Id);
        HashSet<ThreadId> remaining = [.. after.Select(item => item.Id)];

        List<ThreadSummary> added = [];
        List<ThreadSummary> updated = [];
        foreach (ThreadSummary item in after)
        {
            if (!before.TryGetValue(item.Id, out ThreadSummary? previous))
            {
                added.Add(item);
            }
            else if (!SameContent(previous, item))
            {
                updated.Add(item);
            }
        }

        List<ThreadRemoval> removed = [.. _items.Where(item => !remaining.Contains(item.Id)).Select(item => new ThreadRemoval(item.Id, Reason(item.Id, merged)))];
        bool reordered = !_items.Select(item => item.Id).SequenceEqual(after.Select(item => item.Id));
        if (added.Count == 0 && updated.Count == 0 && removed.Count == 0 && !reordered && read.HasMore == _hasMore)
        {
            return null;
        }

        _items = after;
        _hasMore = read.HasMore;
        if (_boundary is null && after.Count > 0)
        {
            _boundary = ThreadSortKey.Of(after[^1]);
        }

        return new ThreadListChange(Generation, [.. after.Select(item => item.Id)], added, updated, removed, read.HasMore);
    }

    /// <summary>
    /// 移除的原因：討論串最後一次出現的相關變更集來自本機操作時是本機操作，其他情形是其他來源。
    /// 讀取期間才到達的變更集比這次合併的更晚，以它為準。
    /// </summary>
    private RemovalReason Reason(ThreadId thread, Dictionary<ThreadId, ChangeOrigin> merged) =>
        (_pending.TryGetValue(thread, out ChangeOrigin origin) || merged.TryGetValue(thread, out origin)) && origin == ChangeOrigin.LocalAction
            ? RemovalReason.LocalAction
            : RemovalReason.OtherSource;

    /// <summary>
    /// 依帳號的有效模式轉換主旨與摘要（套用保護詞，結果由轉換服務快取）。在讀取之後、交出結果之前於背景執行，
    /// 介面執行緒只收到轉換好的文字；資料庫中的主旨與摘要不變。功能關閉時原樣傳回，不呼叫轉換。
    /// </summary>
    private ThreadListRead ConvertForDisplay(ThreadListRead read)
    {
        if (DisplayConversion is not { } conversion || read.Items.Count == 0)
        {
            return read;
        }

        DisplayConversionSnapshot snapshot = conversion.Current;
        if (!snapshot.IsEnabled)
        {
            return read;
        }

        var items = new List<ThreadSummary>(read.Items.Count);
        foreach (ThreadSummary item in read.Items)
        {
            ChineseConversionMode mode = snapshot.ModeFor(item.Account);
            items.Add(mode == ChineseConversionMode.Off
                ? item
                : item with
                {
                    Subject = conversion.ConvertText(item.Subject, mode),
                    Snippet = item.Snippet is { } snippet ? conversion.ConvertText(snippet, mode) : null,
                });
        }

        return read with { Items = items };
    }

    /// <summary>影響清單的顯示設定改變（模式、保護詞、帳號覆寫、引擎的恢復）時，與變更集一樣去抖動後重新查詢已載入的範圍。</summary>
    private void OnDisplayConversionChanged(object? sender, DisplayConversionChangedEventArgs e)
    {
        if (e.AffectsLists)
        {
            ScheduleRequery();
        }
    }

    /// <summary>除了寄件者與收件者以外都是值；兩份清單逐項比較。</summary>
    private static bool SameContent(ThreadSummary x, ThreadSummary y) =>
        x with { Senders = y.Senders, Recipients = y.Recipients } == y
        && x.Senders.SequenceEqual(y.Senders)
        && x.Recipients.SequenceEqual(y.Recipients);

    /// <summary>
    /// 在寫入者的執行緒上被呼叫：只判斷是否相關、記錄每個討論串最後一次出現的來源並排定重新查詢，不讀取資料庫。
    /// </summary>
    private void OnChangeSet(ChangeSet changes)
    {
        lock (_gate)
        {
            if (_disposed || !IsRelevant(changes))
            {
                return;
            }

            foreach (ThreadChange thread in changes.Threads)
            {
                _pending[thread.Thread] = changes.Origin;
            }

            Schedule();
        }
    }

    /// <summary>以去抖動的規則排定計時器。呼叫端持有 <see cref="_gate"/>。</summary>
    private void Schedule()
    {
        // 計時器已經到期、重新查詢還在等待前一個工作時，它開始時會一併涵蓋這次的變動
        if (_requeryStarting)
        {
            return;
        }

        long now = _time.GetTimestamp();
        if (!_debouncing)
        {
            _debouncing = true;
            _firstPending = now;
        }

        TimeSpan untilLatest = MaxDelay - _time.GetElapsedTime(_firstPending, now);
        TimeSpan delay = untilLatest < Quiet ? untilLatest : Quiet;
        _timer!.Change(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// 變更集與查詢相關的條件。依角色解析的檢視，帳號範圍內的帳號變更或集合的結構變更都要重新解析並重新查詢。
    /// 討論串的變更以前後所屬的集合與查詢的集合是否有交集判斷；但集合可能已經改變、而重新解析的讀取還沒完成時，
    /// 已知的集合不可靠，帳號範圍內的任何討論串變更都視為相關。呼叫端持有 <see cref="_gate"/>。
    /// </summary>
    private protected virtual bool IsRelevant(ChangeSet changes)
    {
        if (_resolvesByRole
            && (changes.Accounts.Any(InScope) || changes.Folders.Any(folder => folder.Kind == FolderChangeKind.Structure && InScope(folder.Account))))
        {
            _structureVersion++;
            return true;
        }

        bool resolved = _collectionsVersion == _structureVersion;
        foreach (ThreadChange thread in changes.Threads)
        {
            if (resolved ? InCollections(thread.Before) || InCollections(thread.After) : InScope(thread.Account))
            {
                return true;
            }
        }

        return false;
    }

    private bool InCollections(IReadOnlySet<FolderId> folders) => folders.Any(folder => _collections.Contains(folder.Value));

    private bool InScope(AccountId account) => View.Account is not { } scope || scope == account;

    /// <summary>
    /// 記下讀取時解析出的集合。讀取在看到第 <paramref name="version"/> 個結構變更之後才開始，所以集合反映了它之前的所有結構變更。
    /// 呼叫端持有 <see cref="_gate"/>。
    /// </summary>
    private void Resolved(IReadOnlySet<long> collections, long version)
    {
        if (version >= _collectionsVersion)
        {
            _collections = collections;
            _collectionsVersion = version;
        }
    }

    private void OnDebounceElapsed()
    {
        lock (_gate)
        {
            if (_disposed || _requeryStarting || !_debouncing)
            {
                return;
            }

            _requeryStarting = true;
        }

        _ = RequeryAsync();
    }

    private void Raise(ThreadListChange change)
    {
        lock (_raiseGate)
        {
            if (!_disposed)
            {
                Changed?.Invoke(this, change);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Re-querying a thread list or notifying its subscribers failed; the list stays as it is until the next relevant change")]
    private static partial void RequeryFailed(ILogger logger, Exception exception);
}
