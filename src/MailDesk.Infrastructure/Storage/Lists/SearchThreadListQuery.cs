using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Lists;

/// <summary>
/// 搜尋結果的檢視的即時查詢：分頁、世代、依序送達與去抖動都與一般的清單相同，讀取改由本機搜尋提供，並另有狀態與涵蓋範圍。
/// </summary>
/// <remarks>
/// <para>
/// 第一頁有時間預算：超過時中斷 SQLite 的敘述，傳回空的一頁並把狀態設為沒有完成，已載入的範圍不變；
/// <see cref="DisableTimeBudget"/> 之後再載入就是不設預算地重新執行。載入更多與重新查詢不設預算。
/// 查詢釋放時中斷正在執行的讀取，結果丟棄。
/// </para>
/// <para>
/// 帳號範圍內的任何郵件、討論串或帳號變更，以及集合的結構變更，都可能改變結果（郵件的位置、旗標、索引列與位置的解析），
/// 所以都觸發重新查詢；背景補上索引與簡繁通用的版本改變不發布變更集，另依它們的通知重新查詢。
/// 第一頁完成時與每次重新查詢時重新計算涵蓋範圍，載入更多不計算。
/// </para>
/// </remarks>
internal sealed class SearchThreadListQuery : ThreadListQuery, ISearchThreadListQuery
{
    private static readonly IReadOnlySet<long> NoCollections = new HashSet<long>();

    private readonly IStorageReader _reader;
    private readonly TimeProvider _time;
    private readonly LocalSearch _search;
    private readonly ISearchTextNormalizer _normalizer;
    private readonly ISearchIndexStatus? _indexStatus;
    private readonly TimeSpan _budget;

    // 釋放時取消，中斷正在執行的讀取；之後的讀取一開始就被取消。不釋放：沒有計時器，也不取用等候控制代碼
    private readonly CancellationTokenSource _disposal = new();
    private readonly Lock _statusGate = new();
    private SearchListStatus _status;
    private volatile bool _budgetEnabled = true;

    public SearchThreadListQuery(
        IStorageReader reader,
        IChangeSetFeed changes,
        TimeProvider timeProvider,
        ILogger logger,
        MailboxView view,
        long generation,
        ISearchTextNormalizer normalizer,
        ISearchIndexStatus? indexStatus,
        TimeSpan budget,
        CultureInfo culture)
        : base(reader, changes, timeProvider, logger, view, generation)
    {
        _reader = reader;
        _time = timeProvider;
        _normalizer = normalizer;
        _indexStatus = indexStatus;
        _budget = budget;
        _search = new LocalSearch(normalizer, indexStatus, timeProvider, culture);
        _status = new SearchListStatus(generation, SearchResultState.Searching, null, null);
    }

    public event EventHandler<SearchListStatus>? StatusChanged;

    public SearchListStatus Status
    {
        get
        {
            lock (_statusGate)
            {
                return _status;
            }
        }
    }

    public void DisableTimeBudget() => _budgetEnabled = false;

    internal override void Start()
    {
        base.Start();
        if (_indexStatus is not null)
        {
            _indexStatus.Changed += OnSearchInputChanged;
        }

        _normalizer.VersionChanged += OnSearchInputChanged;
    }

    private protected override async Task<ThreadListRead> ReadPageAsync(ThreadSortKey after, int count, bool first, CancellationToken cancellationToken)
    {
        if (first)
        {
            SearchListStatus current = Status;
            Publish(current with { State = SearchResultState.Searching, Coverage = null });
        }

        bool budget = first && _budgetEnabled;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposal.Token);
        LocalSearchRead read;
        try
        {
            read = await _reader.ReadAsync((connection, transaction) => ReadFirstOrNext(connection, transaction, after, count, first, budget, linked.Token), linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_disposal.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // 已經釋放：基底類別看到釋放後以取消結束這次載入
            return new ThreadListRead(NoCollections, [], false);
        }

        if (read.State == SearchResultState.Incomplete)
        {
            Publish(Status with { State = SearchResultState.Incomplete, Coverage = null });
            return new ThreadListRead(NoCollections, [], false) { Incomplete = true };
        }

        Publish(new SearchListStatus(Generation, read.State, read.Parse, first ? read.Coverage : Status.Coverage));
        return new ThreadListRead(NoCollections, read.Items, read.HasMore);
    }

    private protected override async Task<ThreadListRead> ReadRangeAsync(ThreadSortKey? boundary, int count)
    {
        CancellationToken disposal = _disposal.Token;
        LocalSearchRead read;
        try
        {
            read = await _reader.ReadAsync(
                (connection, transaction) => boundary is { } key
                    ? _search.ReadRange(connection, transaction, View, key, withCoverage: true, disposal)
                    : _search.ReadPage(connection, transaction, View, ThreadSortKey.Top, count, withCoverage: true, disposal),
                disposal).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (disposal.IsCancellationRequested)
        {
            // 已經釋放：基底類別看到釋放後丟棄這次的結果
            return new ThreadListRead(NoCollections, [], false);
        }

        Publish(new SearchListStatus(Generation, read.State, read.Parse, read.Coverage));
        return new ThreadListRead(NoCollections, read.Items, read.HasMore);
    }

    /// <summary>
    /// 帳號範圍內的郵件、討論串或帳號變更，以及集合的結構變更（位置的解析可能改變）。呼叫端持有基底類別的鎖，只能讀取不變的資料。
    /// </summary>
    private protected override bool IsRelevant(ChangeSet changes) =>
        changes.Accounts.Count > 0
        || changes.Folders.Any(folder => folder.Kind == FolderChangeKind.Structure && InScope(folder.Account))
        || changes.Threads.Any(thread => InScope(thread.Account))
        || changes.Messages.Any(message => InScope(message.Account));

    private protected override void OnDisposed()
    {
        if (_indexStatus is not null)
        {
            _indexStatus.Changed -= OnSearchInputChanged;
        }

        _normalizer.VersionChanged -= OnSearchInputChanged;
        _disposal.Cancel();
    }

    /// <summary>
    /// 在讀取交易中執行一頁：第一頁且有時間預算時，在這裡才開始計時（只計算執行的時間），超過時中斷並回報沒有完成。
    /// </summary>
    private LocalSearchRead ReadFirstOrNext(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction,
        ThreadSortKey after,
        int count,
        bool first,
        bool budget,
        CancellationToken cancellationToken)
    {
        if (!budget)
        {
            return _search.ReadPage(connection, transaction, View, after, count, withCoverage: first, cancellationToken);
        }

        using var timer = new CancellationTokenSource(_budget > TimeSpan.Zero ? _budget : Timeout.InfiniteTimeSpan, _time);
        if (_budget <= TimeSpan.Zero)
        {
            timer.Cancel();
        }

        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        try
        {
            return _search.ReadPage(connection, transaction, View, after, count, withCoverage: true, both.Token);
        }
        catch (OperationCanceledException) when (timer.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return LocalSearchRead.TimedOut;
        }
    }

    private bool InScope(AccountId account) => View.Account is not { } scope || scope == account;

    private void OnSearchInputChanged(object? sender, EventArgs e) => ScheduleRequery();

    /// <summary>狀態改變時記錄並通知；與清單的變動依發生的順序送達，釋放之後不再通知。</summary>
    private void Publish(SearchListStatus status)
    {
        lock (_statusGate)
        {
            if (_status.Equals(status))
            {
                return;
            }

            _status = status;
        }

        RaiseUnlessDisposed(() => StatusChanged?.Invoke(this, status));
    }
}
