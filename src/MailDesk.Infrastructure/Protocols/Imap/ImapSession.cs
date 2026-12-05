using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>一個資料夾的 STATUS 結果：成功時有 <see cref="State"/>，資料夾層級的失敗（例如不存在）時有 <see cref="Error"/>。</summary>
/// <param name="Path">資料夾的路徑。</param>
/// <param name="State">伺服器回報的狀態；UIDNEXT 沒有回報或不是正數時其中的 UIDNEXT 為 <see langword="null"/>。</param>
/// <param name="Error">這個資料夾的錯誤。</param>
public sealed record FolderStatus(string Path, FolderServerState? State, MailError? Error);

/// <summary>
/// 一條已驗證的 IMAP 連線，提供同步與下載需要的唯讀操作：列出資料夾、以 EXAMINE 開啟、STATUS、抓取摘要、搜尋 UID、
/// 按部分下載與 IDLE。公開的操作中沒有任何會改變伺服器的命令；抓取內容一律以 <c>BODY.PEEK</c>。
/// </summary>
/// <remarks>
/// <para>
/// 同一條連線同時只能有一個操作，呼叫端要依序呼叫（同步執行者本來就是依序的）；重疊的呼叫擲出 <see cref="InvalidOperationException"/>。
/// </para>
/// <para>
/// 失敗的方式：抓取摘要（<c>Fetch…Async</c>）把失敗放在結果中並交回已收到的資料；其他操作擲出 <see cref="MailErrorException"/>，
/// 原因見它的 <see cref="MailErrorException.Error"/>。呼叫端的取消擲出 <see cref="OperationCanceledException"/>，
/// 命令進行中被取消時 MailKit 會中斷連線。任何失敗之後都要看 <see cref="IsConnected"/>：為 <see langword="false"/> 時這條連線已經不能用，
/// 之後的操作擲出 <see cref="InvalidOperationException"/>，呼叫端要捨棄它並以 <see cref="ImapConnector"/> 建立新的連線。
/// 違反前置條件（例如沒有開啟資料夾、範圍超過 MESSAGELIMIT）擲出 <see cref="ArgumentException"/> 或 <see cref="InvalidOperationException"/>，不會送出任何命令。
/// </para>
/// <para>
/// 這個類別不重試、不退避，也不決定同步的步驟；那些由同步執行者負責。
/// </para>
/// </remarks>
public sealed partial class ImapSession : IAsyncDisposable
{
    /// <summary>結束時等待登出的上限；超過就直接中斷連線。</summary>
    private static readonly TimeSpan LogoutTimeout = TimeSpan.FromSeconds(2);

    private readonly ImapClient _client;
    private readonly ImapWireObserver _observer;
    private readonly MailConnectionOptions _options;
    private readonly ILogger _logger;

    // 事件處理常式在 MailKit 讀取回應的執行緒上執行；以鎖保護它們與呼叫端共用的狀態
    private readonly Lock _lock = new();
    private readonly List<uint> _sequence = [];
    private readonly Dictionary<string, PendingChanges> _unsolicited = new(StringComparer.Ordinal);
    private readonly List<string> _unsolicitedOrder = [];
    private IMailFolder? _folder;
    private FolderServerState? _folderState;
    private FetchCollector? _collector;
    private Action<IdleNotification>? _idleObserver;
    private int _busy;
    private bool _broken;
    private bool _disposed;

    internal ImapSession(
        ImapClient client,
        ImapWireObserver observer,
        ServerCapabilities capabilities,
        ServerQuirks quirks,
        MailConnectionOptions options,
        ILogger logger)
    {
        _client = client;
        _observer = observer;
        Capabilities = capabilities;
        Quirks = quirks;
        _options = options;
        _logger = logger;
    }

    /// <summary>同步使用的伺服器能力：驗證之後伺服器宣告的能力，已套用特例（例如 iCloud 不啟用 QRESYNC）。</summary>
    public ServerCapabilities Capabilities { get; }

    /// <summary>這台伺服器適用的特例。</summary>
    public ServerQuirks Quirks { get; }

    /// <summary>連線還能用。失敗之後為 <see langword="false"/> 時，呼叫端要捨棄這個工作階段並建立新的連線。</summary>
    public bool IsConnected => !_broken && !_disposed && _client.IsConnected;

    /// <summary>目前開啟的資料夾路徑；沒有時為 <see langword="null"/>。</summary>
    public string? ExaminedFolder
    {
        get
        {
            lock (_lock)
            {
                return _folder?.FullName;
            }
        }
    }

    /// <summary>目前開啟的資料夾是以讀寫（SELECT）開啟的；沒有開啟資料夾或以唯讀開啟時為 <see langword="false"/>。</summary>
    public bool OpenedForWriting
    {
        get
        {
            lock (_lock)
            {
                return _folder is { Access: FolderAccess.ReadWrite };
            }
        }
    }

    /// <summary>
    /// 以 LIST 列出個人命名空間中的所有資料夾（不只訂閱的）；伺服器有 LIST-STATUS 時同一個命令一併取得狀態。
    /// 略過帶 <c>\NoSelect</c> 或 <c>\NonExistent</c> 的項目，同一個路徑重複出現時合併、屬性取聯集，並判定處理方式與角色。
    /// </summary>
    /// <exception cref="MailErrorException">
    /// 無法列出；LIST 回應沒有回應碼的 NO 時是 <see cref="MailErrorReason.ServerUnavailable"/>（某些伺服器暫時故障時這樣回應），
    /// 呼叫端不能因此刪除任何集合。
    /// </exception>
    public Task<FolderListing> ListFoldersAsync(CancellationToken cancellationToken = default) =>
        RunAsync(ImapOperation.List, ListFoldersCoreAsync, cancellationToken);

    /// <summary>
    /// 以 EXAMINE（唯讀）開啟資料夾並回傳它的狀態。連線上已有開啟的資料夾時先送 NOOP：某些伺服器對開啟中的資料夾回報過時的狀態，
    /// NOOP 也帶回前一個資料夾尚未送達的變更（之後以 <see cref="TakeUnsolicitedChanges"/> 取出）。
    /// HIGHESTMODSEQ 為 0 時以 <see langword="null"/> 回報；UIDNEXT 沒有回報或不是正數時，以最大的 UID 加一代替並標為估計值
    /// （有 ESEARCH 時以 <c>UID SEARCH RETURN (MAX) ALL</c>，沒有時抓取最後一封的 UID）。
    /// </summary>
    /// <param name="path">資料夾的路徑（<see cref="RemoteFolder.Path"/>）。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="MailErrorException">無法開啟；資料夾不存在時是 <see cref="MailErrorReason.FolderMissing"/>。</exception>
    public Task<FolderServerState> ExamineAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return RunAsync(ImapOperation.Examine, ct => OpenCoreAsync(path, FolderAccess.ReadOnly, ct), cancellationToken);
    }

    /// <summary>
    /// 以 STATUS 取得多個資料夾的狀態（郵件數、未讀數、UIDNEXT、UIDVALIDITY，有 CONDSTORE 時加 HIGHESTMODSEQ），不改變開啟中的資料夾。
    /// 單一資料夾的失敗（例如不存在）放在該資料夾的結果中，不影響其他資料夾。
    /// </summary>
    /// <param name="paths">資料夾的路徑。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <returns>依 <paramref name="paths"/> 的順序，每個路徑一筆。</returns>
    /// <exception cref="MailErrorException">連線層級的失敗（斷線、逾時等）；之前取得的結果不交回，重做即可。</exception>
    public Task<IReadOnlyList<FolderStatus>> GetStatusAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return RunAsync(ImapOperation.Status, ct => StatusCoreAsync(paths, ct), cancellationToken);
    }

    /// <summary>
    /// 取出目前為止記錄的未經請求的變更，依資料夾分組，並清除記錄。每個命令之後呼叫，把其他用戶端造成的刪除與旗標變更套用到本機。
    /// IDLE 期間的變化以 <see cref="IdleAsync"/> 的通知交給呼叫端，不在這裡。
    /// </summary>
    public IReadOnlyList<UnsolicitedChanges> TakeUnsolicitedChanges()
    {
        lock (_lock)
        {
            UnsolicitedChanges[] changes = [.. _unsolicitedOrder.Select(path => _unsolicited[path].ToChanges(path))];
            _unsolicited.Clear();
            _unsolicitedOrder.Clear();
            return changes;
        }
    }

    /// <summary>送出 LOGOUT 並關閉連線。連線已經不能用或登出失敗時直接關閉，不擲出例外。</summary>
    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (IsConnected)
            {
                await _client.DisconnectAsync(true, cancellationToken);
            }
        }
        catch (Exception ex) when (IsProtocolFailure(ex) || ex is OperationCanceledException)
        {
            string errorKind = ex.GetType().Name;
            LogoutFailed(_logger, errorKind);
        }
        finally
        {
            _broken = true;
        }
    }

    /// <summary>在 2 秒內登出（連線還能用時），然後釋放連線。</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (IsConnected && Volatile.Read(ref _busy) == 0)
        {
            using var timeout = new CancellationTokenSource(LogoutTimeout);
            await LogoutAsync(timeout.Token);
        }

        _disposed = true;
        _client.Dispose();
    }

    /// <summary>MailKit 的例外中，代表協定或連線失敗（而不是呼叫端錯誤）的那些。</summary>
    internal static bool IsProtocolFailure(Exception exception) => exception switch
    {
        ServiceNotConnectedException => true,
        ArgumentException or InvalidOperationException or NotSupportedException => false,
        OperationCanceledException => false,
        _ => true,
    };

    private async Task<FolderListing> ListFoldersCoreAsync(CancellationToken cancellationToken)
    {
        FolderNamespace personal = Personal();
        string prefix = Namespace.Prefix;
        StatusItems items = Capabilities.ListStatus ? StatusQuery() : StatusItems.None;
        IList<IMailFolder> folders = await _client.GetFoldersAsync(personal, items, false, cancellationToken);

        // 同一個路徑可能被列出多次（INBOX 不分大小寫）：保留第一次出現的位置，屬性取聯集
        var merged = new Dictionary<string, (IMailFolder Folder, FolderAttributes Attributes)>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (IMailFolder folder in folders)
        {
            string key = string.Equals(folder.FullName, "INBOX", StringComparison.OrdinalIgnoreCase) ? "INBOX" : folder.FullName;
            if (merged.TryGetValue(key, out (IMailFolder Folder, FolderAttributes Attributes) existing))
            {
                merged[key] = (existing.Folder, existing.Attributes | folder.Attributes);
            }
            else
            {
                merged.Add(key, (folder, folder.Attributes));
                order.Add(key);
            }
        }

        var result = new List<RemoteFolder>();
        foreach (string key in order)
        {
            (IMailFolder folder, FolderAttributes attributes) = merged[key];
            if ((attributes & (FolderAttributes.NoSelect | FolderAttributes.NonExistent)) != 0)
            {
                continue;
            }

            result.Add(Describe(folder, attributes, prefix));
        }

        return new FolderListing(result, Capabilities.GmailExtensions);
    }

    /// <summary>把 LIST 回應中的一個資料夾轉成本機的描述：處理方式、角色與（有 LIST-STATUS 時）狀態。</summary>
    private RemoteFolder Describe(IMailFolder folder, FolderAttributes attributes, string namespacePrefix)
    {
        FolderClassification classification = FolderClassifier.Classify(folder.FullName, attributes, namespacePrefix, Capabilities.GmailExtensions);
        return new RemoteFolder
        {
            Path = folder.FullName,
            Delimiter = folder.DirectorySeparator == '\0' ? null : folder.DirectorySeparator,
            Treatment = classification.Treatment,
            Role = classification.Role,
            SystemLabel = classification.SystemLabel,
            Status = Capabilities.ListStatus && folder.UidValidity > 0 ? StatusState(folder) : null,
        };
    }

    /// <summary>開啟資料夾（唯讀或讀寫）並回傳它的狀態；讀寫開啟而伺服器只給唯讀時擲出沒有權限的失敗。</summary>
    private async Task<FolderServerState> OpenCoreAsync(string path, FolderAccess access, CancellationToken cancellationToken)
    {
        IMailFolder? previous;
        lock (_lock)
        {
            previous = _folder;
        }

        if (previous is not null)
        {
            await _client.NoOpAsync(cancellationToken);
        }

        IMailFolder folder = await _client.GetFolderAsync(path, cancellationToken);
        lock (_lock)
        {
            if (previous is not null)
            {
                Detach(previous);
            }

            _folder = null;
            _folderState = null;
            _sequence.Clear();
        }

        await folder.OpenAsync(access, cancellationToken);
        lock (_lock)
        {
            _folder = folder;
            _sequence.AddRange(Enumerable.Repeat(0u, folder.Count));
            Attach(folder);
        }

        if (folder.UidValidity == 0)
        {
            throw new MailErrorException(new MailError(MailErrorReason.UnexpectedResponse, "EXAMINE without UIDVALIDITY"));
        }

        // 伺服器可以把讀寫的開啟降級成唯讀（[READ-ONLY]）；之後的寫入類命令都會被拒，所以現在就停下
        if (access == FolderAccess.ReadWrite && folder.Access != FolderAccess.ReadWrite)
        {
            throw new MailErrorException(new MailError(MailErrorReason.AccessBlocked, "SELECT [READ-ONLY]"));
        }

        uint? uidNext = PositiveUidNext(folder);
        bool estimated = uidNext is null;
        if (estimated)
        {
            uidNext = await EstimateUidNextAsync(folder, cancellationToken);
        }

        var state = new FolderServerState(
            folder.UidValidity,
            uidNext,
            estimated,
            folder.HighestModSeq == 0 ? null : folder.HighestModSeq,
            folder.Count,
            null);
        lock (_lock)
        {
            _folderState = state;
        }

        return state;
    }

    /// <summary>伺服器沒有回報 UIDNEXT 時，以最大的 UID 加一代替；空的資料夾是 1。</summary>
    private async Task<uint> EstimateUidNextAsync(IMailFolder folder, CancellationToken cancellationToken)
    {
        if (folder.Count == 0)
        {
            return 1;
        }

        uint max;
        if (Capabilities.ESearch)
        {
            SearchResults results = await folder.SearchAsync(SearchOptions.Max, SearchQuery.All, cancellationToken);
            if (results.Max is not { } highest)
            {
                return 1;
            }

            max = highest.Id;
        }
        else
        {
            // 沒有 ESEARCH 時取得最後一封的 UID；以序號指定最後一封，避免在 UID 範圍中使用 *
            IList<IMessageSummary> last = await folder.FetchAsync(folder.Count - 1, folder.Count - 1, MessageSummaryItems.UniqueId, cancellationToken);
            if (last.Count == 0 || !last[0].UniqueId.IsValid)
            {
                throw new MailErrorException(new MailError(MailErrorReason.UnexpectedResponse, "EXAMINE last UID missing"));
            }

            max = last[0].UniqueId.Id;
        }

        return max == uint.MaxValue ? max : max + 1;
    }

    private async Task<IReadOnlyList<FolderStatus>> StatusCoreAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        string? examined = ExaminedFolder;
        if (examined is not null && paths.Contains(examined, StringComparer.Ordinal))
        {
            // 對開啟中的資料夾，某些伺服器的 STATUS 回報過時的值；NOOP 讓伺服器先送出累積的變化
            await _client.NoOpAsync(cancellationToken);
        }

        StatusItems items = StatusQuery();
        var results = new List<FolderStatus>(paths.Count);
        foreach (string path in paths)
        {
            try
            {
                IMailFolder folder = await _client.GetFolderAsync(path, cancellationToken);
                await folder.StatusAsync(items, cancellationToken);
                results.Add(folder.UidValidity > 0
                    ? new FolderStatus(path, StatusState(folder), null)
                    : new FolderStatus(path, null, new MailError(MailErrorReason.UnexpectedResponse, "STATUS without UIDVALIDITY")));
            }
            catch (Exception ex) when (ex is ImapCommandException or FolderNotFoundException && _client.IsConnected)
            {
                MailError error = ImapErrorClassifier.Classify(ex, ImapOperation.Status);
                OperationFailed(_logger, ImapOperation.Status, error.Category, error.Reason, error.Diagnostic, true);
                results.Add(new FolderStatus(path, null, error));
            }
        }

        return results;
    }

    private StatusItems StatusQuery() =>
        StatusItems.Count | StatusItems.Unread | StatusItems.UidNext | StatusItems.UidValidity
        | (Capabilities.CondStore ? StatusItems.HighestModSeq : StatusItems.None);

    private static FolderServerState StatusState(IMailFolder folder) => new(
        folder.UidValidity,
        PositiveUidNext(folder),
        false,
        folder.HighestModSeq == 0 ? null : folder.HighestModSeq,
        folder.Count,
        folder.Unread);

    private static uint? PositiveUidNext(IMailFolder folder) =>
        folder.UidNext is { IsValid: true, Id: > 0 } uidNext ? uidNext.Id : null;

    /// <summary>執行一個會擲出例外的操作：檢查前置條件、把協定的失敗轉成 <see cref="MailErrorException"/>、判斷連線是否還能用。</summary>
    private async Task<T> RunAsync<T>(ImapOperation operation, Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        Enter();
        try
        {
            _observer.BeginCommand();
            return await action(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            MarkBrokenIfDisconnected();
            throw;
        }
        catch (MailErrorException ex)
        {
            MarkBrokenIfDisconnected();
            OperationFailed(_logger, operation, ex.Error.Category, ex.Error.Reason, ex.Error.Diagnostic, IsConnected);
            throw;
        }
        catch (Exception ex) when (IsProtocolFailure(ex))
        {
            MarkBrokenIfDisconnected();
            MailError error = ImapErrorClassifier.Classify(ex, operation, _observer.FailureCodes());
            OperationFailed(_logger, operation, error.Category, error.Reason, error.Diagnostic, IsConnected);
            throw new MailErrorException(error, ex);
        }
        finally
        {
            Exit();
        }
    }

    private void Enter()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Interlocked.Exchange(ref _busy, 1) == 1)
        {
            throw new InvalidOperationException("Another operation is in progress on this IMAP connection; operations on one connection must be sequential.");
        }

        if (!IsConnected)
        {
            Volatile.Write(ref _busy, 0);
            throw new InvalidOperationException("The IMAP connection is no longer usable; create a new session.");
        }
    }

    private void Exit() => Volatile.Write(ref _busy, 0);

    private void MarkBrokenIfDisconnected()
    {
        if (!_client.IsConnected)
        {
            _broken = true;
        }
    }

    private IMailFolder RequireFolder()
    {
        lock (_lock)
        {
            return _folder ?? throw new InvalidOperationException("No folder is open; call ExamineAsync first.");
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "IMAP {Operation} failed: {Category}/{Reason} ({Diagnostic}); connection usable: {Usable}")]
    private static partial void OperationFailed(ILogger logger, ImapOperation operation, MailErrorCategory category, MailErrorReason reason, string? diagnostic, bool usable);

    [LoggerMessage(Level = LogLevel.Debug, Message = "IMAP logout did not complete ({ErrorKind}); the connection was closed")]
    private static partial void LogoutFailed(ILogger logger, string errorKind);

    /// <summary>一個資料夾累積的未經請求的變更。</summary>
    private sealed class PendingChanges
    {
        public List<uint> Removed { get; } = [];

        public List<UnsolicitedFlagChange> Flags { get; } = [];

        public int UnresolvedExpunges { get; set; }

        public int? Count { get; set; }

        public UnsolicitedChanges ToChanges(string path) => new()
        {
            FolderPath = path,
            RemovedUids = [.. Removed],
            UnresolvedExpunges = UnresolvedExpunges,
            FlagChanges = [.. Flags],
            Count = Count,
        };
    }
}
