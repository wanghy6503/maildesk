using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.RemoteSearch;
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
/// </para>
/// <para>
/// 第一頁完成時與每次重新查詢時重新計算涵蓋範圍，載入更多不計算。涵蓋範圍的計數要讀範圍內所有的郵件，所以不讓結果等它：
/// 計數在快取中（同一個範圍與結構化條件、之後沒有變更）時隨結果一起發布；否則結果先送達（第一頁的涵蓋範圍是空的，
/// 重新查詢保留上一次的），另一個讀取算好之後再以狀態通知。同時只有一個計算在進行，期間又有要求時，
/// 它結束之後再以最新的資料算一次（延遲合併）；較舊的資料算出的結果不會蓋過較新的。
/// </para>
/// <para>
/// 有遠端搜尋時，第一頁第一次完成（查詢有效、沒有超過時間預算）之後開始一次遠端搜尋；每個帳號的進度放在狀態的
/// <see cref="SearchListStatus.Remote"/>，之後本機的重新查詢沿用最新的遠端進度。帶回的郵件經變更集讓本機查詢重新執行。
/// 查詢釋放時取消遠端搜尋，之後送達的遠端進度丟棄。
/// </para>
/// </remarks>
internal sealed partial class SearchThreadListQuery : ThreadListQuery, ISearchThreadListQuery
{
    private static readonly IReadOnlySet<long> NoCollections = new HashSet<long>();

    private readonly IStorageReader _reader;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly LocalSearch _search;
    private readonly SearchCoverageCache _coverage;
    private readonly ISearchTextNormalizer _normalizer;
    private readonly ISearchIndexStatus? _indexStatus;
    private readonly TimeSpan _budget;
    private readonly CultureInfo _culture;
    private readonly IRemoteSearchService? _remoteSearch;

    // 釋放時取消，中斷正在執行的讀取；之後的讀取一開始就被取消。不釋放：沒有計時器，也不取用等候控制代碼
    private readonly CancellationTokenSource _disposal = new();
    private readonly Lock _statusGate = new();
    private readonly Lock _publishGate = new();
    private SearchListStatus _status;
    private volatile bool _budgetEnabled = true;

    // 以 _statusGate 保護
    private IReadOnlyList<RemoteSearchStatus> _remoteStatuses = [];
    private bool _remoteStarted;
    private IRemoteSearch? _remote;
    private long _coverageVersion = -1;

    // 以 _coverageGate 保護：同時只有一個涵蓋範圍的計算，期間的要求合併為它之後的再一次
    private readonly Lock _coverageGate = new();
    private bool _coverageRunning;
    private bool _coverageAgain;

    public SearchThreadListQuery(
        IStorageReader reader,
        IChangeSetFeed changes,
        TimeProvider timeProvider,
        ILogger logger,
        MailboxView view,
        long generation,
        ISearchTextNormalizer normalizer,
        ISearchIndexStatus? indexStatus,
        SearchCoverageCache coverage,
        TimeSpan budget,
        CultureInfo culture,
        IRemoteSearchService? remoteSearch = null)
        : base(reader, changes, timeProvider, logger, view, generation)
    {
        _reader = reader;
        _time = timeProvider;
        _logger = logger;
        _normalizer = normalizer;
        _indexStatus = indexStatus;
        _coverage = coverage;
        _budget = budget;
        _culture = culture;
        _remoteSearch = remoteSearch;
        _search = new LocalSearch(normalizer, indexStatus, coverage, timeProvider, culture);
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

    public void SearchServerForMore(AccountId account)
    {
        IRemoteSearch? remote;
        lock (_statusGate)
        {
            remote = _remote;
        }

        remote?.SearchMore(account);
    }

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
        long? coverageVersion = first ? _coverage.Version : null;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposal.Token);
        LocalSearchRead read;
        try
        {
            read = await _reader.ReadAsync(
                (connection, transaction) => ReadFirstOrNext(connection, transaction, after, count, budget, coverageVersion, linked.Token),
                linked.Token).ConfigureAwait(false);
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

        if (coverageVersion is { } version)
        {
            await PublishRunAsync(read, version, keepCoverage: false).ConfigureAwait(false);
        }
        else
        {
            Publish(new SearchListStatus(Generation, read.State, read.Parse, Status.Coverage));
        }

        if (first && read.State == SearchResultState.Completed && read.Parse?.Query is { } query)
        {
            StartRemoteSearch(query);
        }

        return new ThreadListRead(NoCollections, read.Items, read.HasMore);
    }

    private protected override async Task<ThreadListRead> ReadRangeAsync(ThreadSortKey? boundary, int count)
    {
        CancellationToken disposal = _disposal.Token;
        long version = _coverage.Version;
        LocalSearchRead read;
        try
        {
            read = await _reader.ReadAsync(
                (connection, transaction) => boundary is { } key
                    ? _search.ReadRange(connection, transaction, View, key, version, disposal)
                    : _search.ReadPage(connection, transaction, View, ThreadSortKey.Top, count, version, disposal),
                disposal).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (disposal.IsCancellationRequested)
        {
            // 已經釋放：基底類別看到釋放後丟棄這次的結果
            return new ThreadListRead(NoCollections, [], false);
        }

        await PublishRunAsync(read, version, keepCoverage: true).ConfigureAwait(false);
        return new ThreadListRead(NoCollections, read.Items, read.HasMore);
    }

    /// <summary>
    /// 發布第一頁或重新查詢的狀態。涵蓋範圍不在快取中時開始計算：計算立即完成（例如讀取是同步的）就隨這次的狀態發布，
    /// 否則這次的狀態先以 <paramref name="keepCoverage"/> 決定的涵蓋範圍發布（保留目前的，或空的），算好之後另外通知。
    /// </summary>
    private async Task PublishRunAsync(LocalSearchRead read, long version, bool keepCoverage)
    {
        Task<CoverageResult?>? computing = read.CoverageMissing ? BeginCoverage() : null;
        bool computed = computing is { IsCompletedSuccessfully: true };
        CoverageResult? result = read.Coverage is { } cached ? new CoverageResult(cached, version)
            : computed ? await computing!.ConfigureAwait(false)
            : null;
        Publish(current =>
        {
            if (result is { } fresh && fresh.Version >= _coverageVersion)
            {
                _coverageVersion = fresh.Version;
                return new SearchListStatus(Generation, read.State, read.Parse, fresh.Coverage);
            }

            return new SearchListStatus(Generation, read.State, read.Parse, keepCoverage ? current.Coverage : null);
        });

        // 在這次的狀態發布之後才接上，算好的涵蓋範圍一定在它之後送達
        if (computing is not null)
        {
            _ = FinishCoverageAsync(computing, published: computed);
        }
    }

    /// <summary>開始計算涵蓋範圍；已經有計算在進行時記下要再算一次，傳回 <see langword="null"/>。</summary>
    private Task<CoverageResult?>? BeginCoverage()
    {
        lock (_coverageGate)
        {
            if (_coverageRunning)
            {
                _coverageAgain = true;
                return null;
            }

            _coverageRunning = true;
        }

        return ComputeCoverageAsync();
    }

    /// <summary>
    /// 等待計算完成並發布（呼叫端還沒有發布它時）；期間有新的要求時以最新的資料再算一次並發布，直到沒有新的要求。
    /// </summary>
    private async Task FinishCoverageAsync(Task<CoverageResult?> computing, bool published)
    {
        CoverageResult? result = await computing.ConfigureAwait(false);
        while (true)
        {
            if (!published && result is not null)
            {
                PublishCoverage(result);
            }

            lock (_coverageGate)
            {
                if (!_coverageAgain || _disposal.IsCancellationRequested)
                {
                    _coverageRunning = false;
                    return;
                }

                _coverageAgain = false;
            }

            result = await ComputeCoverageAsync().ConfigureAwait(false);
            published = false;
        }
    }

    /// <summary>以另一個讀取計算涵蓋範圍；查詢無效、已經釋放或失敗時傳回 <see langword="null"/>（失敗記在日誌）。</summary>
#pragma warning disable CA1031 // 背景的計算沒有人等待：失敗只讓涵蓋範圍維持原狀，不能讓例外遺失在工作中
    private async Task<CoverageResult?> ComputeCoverageAsync()
    {
        CancellationToken disposal = _disposal.Token;
        long version = _coverage.Version;
        try
        {
            SearchCoverage? coverage = await _reader.ReadAsync(
                (connection, transaction) => _search.ReadCoverage(connection, transaction, View, version, disposal),
                disposal).ConfigureAwait(false);
            return coverage is null ? null : new CoverageResult(coverage, version);
        }
        catch (OperationCanceledException) when (disposal.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception)
        {
            CoverageFailed(_logger, exception);
            return null;
        }
    }

    /// <summary>
    /// 把另外算好的涵蓋範圍放進目前的狀態：只在狀態是完成時，而且不蓋過以較新的資料算出的涵蓋範圍。
    /// </summary>
    private void PublishCoverage(CoverageResult result)
    {
        try
        {
            Publish(current =>
            {
                if (current.State != SearchResultState.Completed || result.Version < _coverageVersion)
                {
                    return current;
                }

                _coverageVersion = result.Version;
                return current with { Coverage = result.Coverage };
            });
        }
        catch (Exception exception)
        {
            CoverageFailed(_logger, exception);
        }
    }
#pragma warning restore CA1031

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
        IRemoteSearch? remote;
        lock (_statusGate)
        {
            remote = _remote;
            _remote = null;
        }

        remote?.Dispose();
    }

    /// <summary>開始遠端搜尋（每個查詢只有一次）；已經釋放時立即取消它。</summary>
    private void StartRemoteSearch(SearchNode query)
    {
        if (_remoteSearch is null)
        {
            return;
        }

        lock (_statusGate)
        {
            if (_remoteStarted || _disposal.IsCancellationRequested)
            {
                return;
            }

            _remoteStarted = true;
        }

        IRemoteSearch remote = _remoteSearch.Start(View, query, _culture, OnRemoteChanged);
        lock (_statusGate)
        {
            if (!_disposal.IsCancellationRequested)
            {
                _remote = remote;
                return;
            }
        }

        remote.Dispose();
    }

    /// <summary>遠端搜尋的進度：沿用目前本機的狀態，換上新的遠端進度。</summary>
    private void OnRemoteChanged(IReadOnlyList<RemoteSearchStatus> statuses)
    {
        lock (_statusGate)
        {
            _remoteStatuses = statuses;
        }

        Publish(current => current);
    }

    /// <summary>
    /// 在讀取交易中執行一頁：第一頁且有時間預算時，在這裡才開始計時（只計算執行的時間），超過時中斷並回報沒有完成。
    /// </summary>
    private LocalSearchRead ReadFirstOrNext(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction,
        ThreadSortKey after,
        int count,
        bool budget,
        long? coverageVersion,
        CancellationToken cancellationToken)
    {
        if (!budget)
        {
            return _search.ReadPage(connection, transaction, View, after, count, coverageVersion, cancellationToken);
        }

        using var timer = new CancellationTokenSource(_budget > TimeSpan.Zero ? _budget : Timeout.InfiniteTimeSpan, _time);
        if (_budget <= TimeSpan.Zero)
        {
            timer.Cancel();
        }

        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        try
        {
            return _search.ReadPage(connection, transaction, View, after, count, coverageVersion, both.Token);
        }
        catch (OperationCanceledException) when (timer.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return LocalSearchRead.TimedOut;
        }
    }

    private bool InScope(AccountId account) => View.Account is not { } scope || scope == account;

    private void OnSearchInputChanged(object? sender, EventArgs e) => ScheduleRequery();

    /// <summary>
    /// 狀態改變時記錄並通知；與清單的變動依發生的順序送達，釋放之後不再通知。本機的狀態一律帶著最新的遠端進度。
    /// </summary>
    private void Publish(SearchListStatus status) => Publish(_ => status);

    /// <summary>
    /// 以目前的狀態算出新的狀態（換上最新的遠端進度）並通知。本機的讀取與遠端的進度來自不同的執行緒，
    /// 所以「記錄與通知」整體依序進行，最後送達的一定是記錄的狀態。
    /// </summary>
    private void Publish(Func<SearchListStatus, SearchListStatus> next)
    {
        lock (_publishGate)
        {
            SearchListStatus status;
            lock (_statusGate)
            {
                status = next(_status) with { Remote = _remoteStatuses };
                if (_status.Equals(status))
                {
                    return;
                }

                _status = status;
            }

            RaiseUnlessDisposed(() => StatusChanged?.Invoke(this, status));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Computing the coverage of a search failed; the coverage stays as it was until the next re-query")]
    private static partial void CoverageFailed(ILogger logger, Exception exception);

    /// <summary>算好的涵蓋範圍與開始讀取之前的快取版本（版本較大的資料較新）。</summary>
    private sealed record CoverageResult(SearchCoverage Coverage, long Version);
}
