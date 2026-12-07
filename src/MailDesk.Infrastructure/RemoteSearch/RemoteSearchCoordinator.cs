using System.Globalization;
using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.RemoteSearch;

/// <summary>
/// 遠端搜尋的協調：規劃每個帳號要搜尋的資料夾與條件，經帳號的同步執行者逐一搜尋，把命中依 UID 由大到小、在資料夾之間輪流排列，
/// 每次取最多 <see cref="BatchSize"/> 個需要帶進本機的命中（本機沒有副本，或只有標頭），本機沒有的以完整摘要抓取並寫入，
/// 再以互動優先級的按需下載取得只有標頭的郵件的內文。
/// </summary>
/// <remarks>
/// <para>
/// 帳號的狀態：查詢只有本機條件時是沒有執行（<see cref="RemoteSearchReason.LocalConditionsOnly"/>）；帳號離線時是需要連線，
/// 停用、需要使用者處理或沒有同步執行者時是沒有在同步；連線中、同步中或已同步時執行。伺服器回報不支援 UTF-8 字元集時，
/// 這個帳號停止遠端搜尋並回報伺服器不支援；其他失敗依錯誤的類別回報需要連線、沒有在同步或失敗，不另外通知，也不影響本機的結果。
/// 本機已有內文的命中不必帶回，所以不算在每次的上限內；上限之外還有需要帶回的命中時是「還有更多」。
/// </para>
/// <para>日誌只記錄帳號與資料夾的識別碼、數量與錯誤的類別，不記錄查詢文字、位址與主旨。</para>
/// </remarks>
public sealed partial class RemoteSearchCoordinator : IRemoteSearchService
{
    /// <summary>每個帳號每次最多帶回的郵件數（「再找 200 封」的 200）。</summary>
    public const int BatchSize = 200;

    /// <summary>判斷命中是否已在本機時，一次讀取的命中數。</summary>
    private const int LocalityChunk = 500;

    private readonly IStorageReader _reader;
    private readonly IMailSyncService _sync;
    private readonly IRemoteSearchGateway _gateway;
    private readonly IMessageContentService _content;
    private readonly ISearchTextNormalizer _normalizer;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    /// <param name="reader">讀取範圍、目錄、資料夾與命中是否已在本機。</param>
    /// <param name="sync">帳號的同步狀態。</param>
    /// <param name="gateway">在帳號的同步執行者上搜尋與帶回命中。</param>
    /// <param name="content">內文的按需下載（互動優先級）。</param>
    /// <param name="normalizer">簡繁通用的正規化；開啟時文字以原文與正規化值送出。</param>
    /// <param name="time">現在時間與本機時區（日期條件的界線）。</param>
    /// <param name="logger">日誌。</param>
    public RemoteSearchCoordinator(
        IStorageReader reader,
        IMailSyncService sync,
        IRemoteSearchGateway gateway,
        IMessageContentService content,
        ISearchTextNormalizer normalizer,
        TimeProvider time,
        ILogger<RemoteSearchCoordinator> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(sync);
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(normalizer);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _sync = sync;
        _gateway = gateway;
        _content = content;
        _normalizer = normalizer;
        _time = time;
        _logger = logger;
    }

    public IRemoteSearch Start(MailboxView view, SearchNode query, CultureInfo culture, Action<IReadOnlyList<RemoteSearchStatus>> changed)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(culture);
        ArgumentNullException.ThrowIfNull(changed);
        var session = new Session(this, view, query, culture, changed);
        session.Begin();
        return session;
    }

    /// <summary>錯誤對應到的原因：不支援 UTF-8 字元集是伺服器不支援，網路與伺服器暫時的問題是需要連線，驗證與政策是沒有在同步，其他是失敗。</summary>
    internal static RemoteSearchReason ReasonFor(MailError error)
    {
        if (ImapErrorClassifier.HasResponseCode(error, "BADCHARSET"))
        {
            return RemoteSearchReason.NotSupported;
        }

        return error.Category switch
        {
            MailErrorCategory.Network => RemoteSearchReason.NeedsConnection,
            MailErrorCategory.Server when error.Reason is MailErrorReason.ServerUnavailable or MailErrorReason.TooManyConnections => RemoteSearchReason.NeedsConnection,
            MailErrorCategory.Authentication or MailErrorCategory.Policy => RemoteSearchReason.NotSyncing,
            _ => RemoteSearchReason.Failed,
        };
    }

    private static RemoteSearchReason? ReasonFor(AccountSyncStatus? status) => status?.State switch
    {
        AccountSyncState.Connecting or AccountSyncState.Syncing or AccountSyncState.Synced => null,
        AccountSyncState.Offline => RemoteSearchReason.NeedsConnection,
        _ => RemoteSearchReason.NotSyncing,
    };

    private static CollectionRole Role(string role) => role switch
    {
        "inbox" => CollectionRole.Inbox,
        "sent" => CollectionRole.Sent,
        MailSql.DraftsRole => CollectionRole.Drafts,
        "archive" => CollectionRole.Archive,
        MailSql.AllRole => CollectionRole.All,
        MailSql.JunkRole => CollectionRole.Junk,
        MailSql.TrashRole => CollectionRole.Trash,
        _ => CollectionRole.General,
    };

    /// <summary>在一個讀取交易中讀出範圍、目錄、帳號與有檢查點的資料夾，規劃每個帳號。</summary>
    private Task<List<(RemoteSearchAccount Account, RemoteSearchPlan Plan)>> PlanAsync(MailboxView view, SearchNode query, CultureInfo culture, CancellationToken cancellationToken)
    {
        TimeZoneInfo zone = _time.LocalTimeZone;
        DateOnly today = SearchValues.Today(_time.GetUtcNow(), zone);
        return _reader.ReadAsync(
            (connection, transaction) =>
            {
                SearchCatalog catalog = SearchCatalogReader.Read(connection, transaction, culture);
                FolderId[] scope = [.. ThreadListReader.ResolveCollections(connection, transaction, view).Select(id => new FolderId(id))];
                List<(long Id, string Address, string Name, long UsesLabels)> accounts = connection.Query<(long, string, string, long)>(
                    "SELECT id, address, display_name, uses_labels FROM account WHERE kind = 'server' AND (@Account IS NULL OR id = @Account) ORDER BY id",
                    new { Account = view.Account?.Value },
                    transaction).AsList();
                ILookup<long, RemoteSearchFolder> folders = connection.Query<(long Id, long Account, string Path, string Role)>(
                    "SELECT f.id, f.account_id, f.path, f.role FROM folder f WHERE f.kind = 'folder' AND EXISTS (SELECT 1 FROM folder_sync s WHERE s.folder_id = f.id)",
                    transaction: transaction).ToLookup(row => row.Account, row => new RemoteSearchFolder(new FolderId(row.Id), row.Path, Role(row.Role)));
                var planner = new RemoteSearchPlanner(catalog.Locations, _normalizer, today, zone);
                var plans = new List<(RemoteSearchAccount, RemoteSearchPlan)>();
                foreach ((long id, string address, string name, long usesLabels) in accounts)
                {
                    var account = new RemoteSearchAccount(new AccountId(id), address, name, usesLabels != 0);
                    plans.Add((account, planner.Plan(query, account, [.. folders[id]], scope, view.SearchIncludesTrashAndSpam)));
                }

                return plans;
            },
            cancellationToken);
    }

    /// <summary>命中中已經在本機而且有內文的那些（不必帶回）。</summary>
    private Task<HashSet<Hit>> CompleteLocallyAsync(IReadOnlyList<Hit> hits, CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) =>
            {
                var complete = new HashSet<Hit>();
                foreach (IGrouping<(FolderId Folder, uint Validity), Hit> group in hits.GroupBy(hit => (hit.Folder, hit.Validity)))
                {
                    IEnumerable<long> found = connection.Query<long>(
                        """
                        SELECT p.uid FROM placement p JOIN message m ON m.id = p.message_id
                        WHERE p.folder_id = @Folder AND p.uid_validity = @Validity AND m.download_state >= 1
                          AND p.uid IN (SELECT value FROM json_each(@Uids))
                        """,
                        new { Folder = group.Key.Folder.Value, Validity = (long)group.Key.Validity, Uids = MailSql.JsonArray(group.Select(hit => (long)hit.Uid)) },
                        transaction);
                    complete.UnionWith(found.Select(uid => new Hit(group.Key.Folder, group.Key.Validity, (uint)uid)));
                }

                return complete;
            },
            cancellationToken);

    /// <summary>郵件中只有標頭的那些，保持原本的順序。</summary>
    private async Task<List<MessageId>> HeadersOnlyAsync(IReadOnlyList<MessageId> messages, CancellationToken cancellationToken)
    {
        if (messages.Count == 0)
        {
            return [];
        }

        HashSet<long> headersOnly = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<long>(
                "SELECT id FROM message WHERE download_state = 0 AND id IN (SELECT value FROM json_each(@Ids))",
                new { Ids = MailSql.JsonArray(messages.Select(message => message.Value)) },
                transaction).ToHashSet(),
            cancellationToken);
        return [.. messages.Where(message => headersOnly.Contains(message.Value)).Distinct()];
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Remote search: account {AccountId} planned as {Outcome} with {Folders} folder(s)")]
    private static partial void Planned(ILogger logger, long accountId, RemoteSearchPlanOutcome outcome, int folders);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Remote search: account {AccountId} found {Hits} hit(s); {Selected} selected, {Written} written, {Downloaded} bodies downloaded, more: {HasMore}")]
    private static partial void BatchDone(ILogger logger, long accountId, int hits, int selected, int written, int downloaded, bool hasMore);

    [LoggerMessage(Level = LogLevel.Information, Message = "Remote search: account {AccountId} stopped: {Category}/{Reason} ({Diagnostic}), reported as {Status}")]
    private static partial void AccountStopped(ILogger logger, long accountId, MailErrorCategory category, MailErrorReason reason, string? diagnostic, RemoteSearchReason status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Remote search: account {AccountId} failed unexpectedly; the local results are not affected")]
    private static partial void AccountFailed(ILogger logger, Exception exception, long accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Remote search could not be planned; the local results are not affected")]
    private static partial void PlanningFailed(ILogger logger, Exception exception);

    /// <summary>一個命中：資料夾、搜尋時的世代與 UID。</summary>
    private readonly record struct Hit(FolderId Folder, uint Validity, uint Uid);

    /// <summary>一個帳號在這次搜尋中的進度；只在持有 <see cref="Session"/> 的鎖時讀寫 <see cref="Status"/> 與 <see cref="Running"/>。</summary>
    private sealed class AccountSearch(RemoteSearchAccount account, RemoteSearchPlan plan, RemoteSearchStatus status)
    {
        public RemoteSearchAccount Account { get; } = account;

        public RemoteSearchPlan Plan { get; } = plan;

        public RemoteSearchStatus Status { get; set; } = status;

        public bool Running { get; set; }

        /// <summary>全部的命中，依 UID 由大到小、在資料夾之間輪流排列。</summary>
        public List<Hit> Order { get; set; } = [];

        /// <summary><see cref="Order"/> 中下一個還沒看過的命中。</summary>
        public int Cursor { get; set; }

        /// <summary>這次搜尋帶進本機（寫入或下載了內文）的郵件。</summary>
        public HashSet<MessageId> BroughtIn { get; } = [];
    }

    private sealed class Session : IRemoteSearch
    {
        private readonly RemoteSearchCoordinator _owner;
        private readonly MailboxView _view;
        private readonly SearchNode _query;
        private readonly CultureInfo _culture;
        private readonly Action<IReadOnlyList<RemoteSearchStatus>> _changed;

        // 釋放時取消；不釋放：沒有計時器，也不取用等候控制代碼
        private readonly CancellationTokenSource _cancel = new();
        private readonly Lock _gate = new();
        private readonly Lock _publishGate = new();
        private readonly SortedDictionary<long, AccountSearch> _accounts = [];
        private bool _disposed;

        public Session(RemoteSearchCoordinator owner, MailboxView view, SearchNode query, CultureInfo culture, Action<IReadOnlyList<RemoteSearchStatus>> changed)
        {
            _owner = owner;
            _view = view;
            _query = query;
            _culture = culture;
            _changed = changed;
        }

        public IReadOnlyList<RemoteSearchStatus> Statuses
        {
            get
            {
                lock (_gate)
                {
                    return Snapshot();
                }
            }
        }

        private CancellationToken Token => _cancel.Token;

        public void Begin() => _ = Task.Run(RunAsync, CancellationToken.None);

        public void SearchMore(AccountId account)
        {
            AccountSearch? search;
            lock (_gate)
            {
                if (_disposed || !_accounts.TryGetValue(account.Value, out search) || search.Running || !search.Status.HasMore)
                {
                    return;
                }

                search.Running = true;
                search.Status = Searching(search);
            }

            Publish();
            _ = Task.Run(() => GuardAsync(search, () => NextBatchAsync(search)), CancellationToken.None);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
            }

            _cancel.Cancel();
        }

        private static RemoteSearchStatus Searching(AccountSearch search) =>
            new(search.Account.Id, RemoteSearchState.Searching, search.BroughtIn.Count, false, RemoteSearchReason.None);

        private static RemoteSearchStatus NotRun(AccountId account, RemoteSearchReason reason, int fetched = 0) =>
            new(account, RemoteSearchState.NotRun, fetched, false, reason);

        /// <summary>依輪流的順序排列：每個資料夾的命中由大到小，一輪各取一個。</summary>
        private static List<Hit> Interleave(List<List<Hit>> folders)
        {
            var order = new List<Hit>();
            for (int index = 0; folders.Any(hits => index < hits.Count); index++)
            {
                order.AddRange(folders.Where(hits => index < hits.Count).Select(hits => hits[index]));
            }

            return order;
        }

        private async Task RunAsync()
        {
            List<AccountSearch> runs;
            try
            {
                List<(RemoteSearchAccount Account, RemoteSearchPlan Plan)> plans = await _owner.PlanAsync(_view, _query, _culture, Token);
                runs = [];
                lock (_gate)
                {
                    foreach ((RemoteSearchAccount account, RemoteSearchPlan plan) in plans)
                    {
                        Planned(_owner._logger, account.Id.Value, plan.Outcome, plan.Folders.Count);
                        RemoteSearchStatus status;
                        switch (plan.Outcome)
                        {
                            case RemoteSearchPlanOutcome.NotApplicable:
                                continue;
                            case RemoteSearchPlanOutcome.LocalConditionsOnly:
                                status = NotRun(account.Id, RemoteSearchReason.LocalConditionsOnly);
                                break;
                            default:
                                status = ReasonFor(_owner._sync.StatusOf(account.Id)) is { } reason
                                    ? NotRun(account.Id, reason)
                                    : new RemoteSearchStatus(account.Id, RemoteSearchState.Searching, 0, false, RemoteSearchReason.None);
                                break;
                        }

                        var search = new AccountSearch(account, plan, status) { Running = status.State == RemoteSearchState.Searching };
                        _accounts[account.Id.Value] = search;
                        if (search.Running)
                        {
                            runs.Add(search);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (Token.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // 遠端搜尋的任何失敗都不能影響本機的結果；記錄後不顯示遠端的狀態
            catch (Exception exception)
#pragma warning restore CA1031
            {
                PlanningFailed(_owner._logger, exception);
                return;
            }

            Publish();
            await Task.WhenAll(runs.Select(search => GuardAsync(search, () => SearchAccountAsync(search))));
        }

        /// <summary>執行一個帳號的工作；失敗時依錯誤回報原因，取消時不再改變狀態。</summary>
        private async Task GuardAsync(AccountSearch search, Func<Task> work)
        {
            try
            {
                await work();
            }
            catch (OperationCanceledException) when (Token.IsCancellationRequested)
            {
                // 離開搜尋或查詢改變：狀態已經不會再送出
            }
            catch (MailErrorException exception)
            {
                RemoteSearchReason reason = ReasonFor(exception.Error);
                AccountStopped(_owner._logger, search.Account.Id.Value, exception.Error.Category, exception.Error.Reason, exception.Error.Diagnostic, reason);
                Update(search, NotRun(search.Account.Id, reason, search.BroughtIn.Count), finished: true);
            }
#pragma warning disable CA1031 // 遠端搜尋的任何失敗都不能影響本機的結果；記錄後回報失敗
            catch (Exception exception)
#pragma warning restore CA1031
            {
                AccountFailed(_owner._logger, exception, search.Account.Id.Value);
                Update(search, NotRun(search.Account.Id, RemoteSearchReason.Failed, search.BroughtIn.Count), finished: true);
            }
            finally
            {
                lock (_gate)
                {
                    search.Running = false;
                }
            }
        }

        /// <summary>在帳號的每個資料夾搜尋（每個資料夾一個命令），然後帶回第一段。</summary>
        private async Task SearchAccountAsync(AccountSearch search)
        {
            var folders = new List<List<Hit>>();
            foreach (RemoteFolderQuery folder in search.Plan.Folders)
            {
                Token.ThrowIfCancellationRequested();
                RemoteFolderHits hits = await _owner._gateway.SearchAsync(search.Account.Id, folder.Folder.Id, folder.Query, Token);
                folders.Add([.. hits.Uids.OrderDescending().Select(uid => new Hit(folder.Folder.Id, hits.UidValidity, uid))]);
            }

            search.Order = Interleave(folders);
            await NextBatchAsync(search);
        }

        /// <summary>
        /// 帶回下一段：從游標起取最多 200 個需要帶回的命中，依資料夾以一個命令抓取本機沒有的郵件並寫入，
        /// 再以互動優先級下載只有標頭的郵件的內文；最後判斷之後是否還有需要帶回的命中。
        /// </summary>
        private async Task NextBatchAsync(AccountSearch search)
        {
            List<Hit> selected = [];
            int cursor = search.Cursor;
            while (cursor < search.Order.Count && selected.Count < BatchSize)
            {
                List<Hit> chunk = search.Order.GetRange(cursor, Math.Min(LocalityChunk, search.Order.Count - cursor));
                HashSet<Hit> complete = await _owner.CompleteLocallyAsync(chunk, Token);
                foreach (Hit hit in chunk)
                {
                    if (selected.Count == BatchSize)
                    {
                        break;
                    }

                    cursor++;
                    if (!complete.Contains(hit))
                    {
                        selected.Add(hit);
                    }
                }
            }

            search.Cursor = cursor;
            var messages = new List<MessageId>();
            int written = 0;
            foreach (IGrouping<(FolderId Folder, uint Validity), Hit> group in selected.GroupBy(hit => (hit.Folder, hit.Validity)))
            {
                Token.ThrowIfCancellationRequested();
                RemoteBringInResult result = await _owner._gateway.BringInAsync(search.Account.Id, group.Key.Folder, group.Key.Validity, [.. group.Select(hit => hit.Uid)], Token);
                messages.AddRange(result.Messages);
                written += result.Written.Count;
                lock (_gate)
                {
                    search.BroughtIn.UnionWith(result.Written);
                    search.Status = Searching(search);
                }

                Publish();
            }

            int downloaded = 0;
            RemoteSearchReason? failure = null;
            List<MessageId> headersOnly = await _owner.HeadersOnlyAsync(messages, Token);
            if (headersOnly.Count > 0)
            {
                IReadOnlyList<MessageContentResult> results = await _owner._content.RequestBodiesAsync(new BodyRequest(headersOnly), Token);
                foreach (MessageContentResult result in results)
                {
                    switch (result.Outcome)
                    {
                        case ContentOutcome.Completed:
                            downloaded++;
                            lock (_gate)
                            {
                                search.BroughtIn.Add(result.Message);
                            }

                            break;
                        case ContentOutcome.NeedsConnection:
                            failure ??= RemoteSearchReason.NeedsConnection;
                            break;
                        case ContentOutcome.AccountNotSyncing:
                            failure ??= RemoteSearchReason.NotSyncing;
                            break;
                        case ContentOutcome.AccountError:
                            failure ??= RemoteSearchReason.Failed;
                            break;
                    }
                }
            }

            bool hasMore = failure is null && await HasMoreAsync(search);
            BatchDone(_owner._logger, search.Account.Id.Value, search.Order.Count, selected.Count, written, downloaded, hasMore);
            Update(search, failure is { } reason
                ? NotRun(search.Account.Id, reason, search.BroughtIn.Count)
                : new RemoteSearchStatus(search.Account.Id, RemoteSearchState.Completed, search.BroughtIn.Count, hasMore, RemoteSearchReason.None),
                finished: true);
        }

        /// <summary>游標之後還有需要帶回的命中（本機沒有副本或只有標頭）。</summary>
        private async Task<bool> HasMoreAsync(AccountSearch search)
        {
            for (int cursor = search.Cursor; cursor < search.Order.Count; cursor += LocalityChunk)
            {
                List<Hit> chunk = search.Order.GetRange(cursor, Math.Min(LocalityChunk, search.Order.Count - cursor));
                HashSet<Hit> complete = await _owner.CompleteLocallyAsync(chunk, Token);
                if (chunk.Any(hit => !complete.Contains(hit)))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>改變帳號的狀態並送出；<paramref name="finished"/> 時這一段結束（同一個鎖中，所以看到結束的狀態就可以再找下一段）。</summary>
        private void Update(AccountSearch search, RemoteSearchStatus status, bool finished)
        {
            lock (_gate)
            {
                search.Status = status;
                search.Running &= !finished;
            }

            Publish();
        }

        private List<RemoteSearchStatus> Snapshot() => [.. _accounts.Values.Select(search => search.Status)];

        /// <summary>送出目前的狀態；依序呼叫，所以後一次一定是較新的狀態。釋放之後不再送出。</summary>
        private void Publish()
        {
            lock (_publishGate)
            {
                List<RemoteSearchStatus> snapshot;
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    snapshot = Snapshot();
                }

                _changed(snapshot);
            }
        }
    }
}
