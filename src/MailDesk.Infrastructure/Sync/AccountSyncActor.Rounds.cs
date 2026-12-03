using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sync;

/// <summary>完整的一輪、快速同步、列出資料夾與孤兒的清除。</summary>
public sealed partial class AccountSyncActor
{
    /// <summary>
    /// 完整的一輪：需要時列出資料夾，依規劃器的順序處理每個被同步的資料夾（正在退避的除外，使用者的立即同步重試所有資料夾），
    /// 然後排定下一輪並清除可以清除的孤兒。
    /// </summary>
    private async Task RunFullRoundAsync(bool retryAllFolders)
    {
        if (_listingDue || _folders is null || _lastListingAt is not { } listed || Now - listed >= FolderListingInterval)
        {
            await ListFoldersAsync();
        }

        StartIdleIfNeeded();
        IReadOnlyDictionary<string, FolderServerState>? listedStatus = _listedStatus;
        _listedStatus = null;
        bool moreWork = false;
        foreach (SyncedFolder scheduled in SyncRoundSchedule.Order(_folders!.Select(folder => folder.Scheduled)))
        {
            _stop.ThrowIfCancellationRequested();
            SyncFolder folder = _folders!.First(f => f.Id == scheduled.Id);
            FolderSyncState state = StateOf(folder.Id);
            if (!retryAllFolders && state.RetryAt is { } retryAt && Now < retryAt)
            {
                continue;
            }

            moreWork |= await RunFolderAsync(folder, SyncPass.Full, listedStatus?.GetValueOrDefault(folder.Path));
        }

        _lastFullRoundCompletedAt = Now;
        NextRound next = SyncRoundSchedule.AfterFullRound(moreWork);
        _nextFullRoundAt = Now + next.Delay;
        if (_pollInsteadOfIdle && _nextPollAt is null)
        {
            _nextPollAt = Now + SyncRoundSchedule.QuickPollInterval;
        }

        Republish();
        await SweepOrphansAsync();
    }

    /// <summary>快速同步：只處理 IDLE 的資料夾；沒有 IDLE 時之後每 60 秒輪詢。</summary>
    private async Task RunQuickSyncAsync(string folderPath)
    {
        // 正在退避的資料夾不做快速同步，等它的下一次嘗試
        if (FolderByPath(folderPath) is { } folder && (StateOf(folder.Id).RetryAt is not { } retryAt || Now >= retryAt))
        {
            await RunFolderAsync(folder, SyncPass.Quick, null);
        }

        if (_pollInsteadOfIdle)
        {
            _nextPollAt = Now + SyncRoundSchedule.AfterQuickSync(idleSupported: false).Delay;
        }
    }

    /// <summary>
    /// 列出資料夾並在一個交易中寫成集合：使用標籤的帳號在建立任何集合之前寫入是否使用標籤；伺服器上已不存在的資料夾刪除。
    /// 列出失敗（包括 NO）時不寫入任何東西，所以不會刪除任何集合。
    /// </summary>
    private async Task ListFoldersAsync()
    {
        Publish(AccountSyncState.Syncing, activity: new SyncActivity(SyncActivityKind.ListingFolders, SyncPass.Full, null, null, 0, null));
        FolderListing listing = await CommandAsync((session, ct) => session.ListFoldersAsync(ct));
        await ApplyUnsolicitedChangesAsync();

        (long usesLabels, long collections) = await _deps.Reader.ReadAsync(
            (connection, transaction) => connection.QuerySingleOrDefault<(long, long)>(
                "SELECT uses_labels, (SELECT count(*) FROM folder WHERE account_id = @Id AND kind <> 'view') FROM account WHERE id = @Id",
                new { Id = _account.Value },
                transaction),
            _abort);
        if (collections > 0 && (usesLabels != 0) != listing.UsesLabels)
        {
            // 是否使用標籤在第一次連線後就不再改變；伺服器的宣告變了表示回應不可信
            throw new AccountFailureException(new MailError(MailErrorReason.UnexpectedResponse, "LIST label capability changed"), staleConnection: false);
        }

        ListingResult result = await _deps.Writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, transaction => WriteListing(transaction, listing), CancellationToken.None);
        foreach (FolderId removed in result.Removed)
        {
            _folderStates.Remove(removed);
        }

        _folders = result.Folders;
        _labels = result.Labels;
        _lastListingAt = Now;
        _listingDue = false;
        _listedStatus = listing.Folders
            .Where(folder => folder.Treatment == FolderTreatment.Synced && folder.Status is { UidNext: not null })
            .ToDictionary(folder => folder.Path, folder => folder.Status!, StringComparer.Ordinal);
        FoldersListed(_logger, _account.Value, result.Folders.Count, result.Removed.Count);
    }

    private ListingResult WriteListing(IWriteTransaction transaction, FolderListing listing)
    {
        MailStore store = _deps.Store;
        store.SetUsesLabels(transaction, _account, listing.UsesLabels);
        List<(long Id, string Kind)> existing = transaction.Query(
            "SELECT id, kind FROM folder WHERE account_id = @account AND kind IN ('folder', 'label')",
            r => (r.GetInt64(0), r.GetString(1)),
            ("@account", _account.Value));

        var kept = new HashSet<long>();
        var synced = new List<(FolderId Id, string Path)>();
        var labels = new Dictionary<string, FolderId>(StringComparer.Ordinal);
        var systemLabels = new Dictionary<GmailSystemLabel, FolderId>();
        string? labelDelimiter = null;
        string? folderDelimiter = null;
        foreach (RemoteFolder remote in listing.Folders)
        {
            bool isLabel = remote.Treatment == FolderTreatment.Label;
            if (remote.Treatment == FolderTreatment.Ignored || (isLabel && !listing.UsesLabels))
            {
                continue;
            }

            string? delimiter = remote.Delimiter?.ToString();
            FolderId id = store.UpsertCollection(transaction, _account, isLabel ? CollectionKind.Label : CollectionKind.Folder, remote.Path, delimiter, remote.Role);
            kept.Add(id.Value);
            if (isLabel)
            {
                labels[remote.Path] = id;
                labelDelimiter ??= delimiter;
                if (remote.SystemLabel is { } system)
                {
                    systemLabels[system] = id;
                }
            }
            else
            {
                synced.Add((id, remote.Path));
                folderDelimiter ??= delimiter;
            }
        }

        var removed = new List<FolderId>();
        foreach ((long id, string _) in existing.Where(row => !kept.Contains(row.Id)))
        {
            store.DeleteCollection(transaction, new FolderId(id));
            removed.Add(new FolderId(id));
        }

        // 角色以儲存的結果為準：被同一帳號的其他集合佔用或使用者指定的角色不被偵測覆蓋
        Dictionary<long, string> roles = transaction.Query(
                "SELECT id, role FROM folder WHERE account_id = @account AND kind = 'folder'",
                r => (Id: r.GetInt64(0), Role: r.GetString(1)),
                ("@account", _account.Value))
            .ToDictionary(row => row.Id, row => row.Role);
        SyncFolder[] folders = [.. synced.Select(entry => new SyncFolder(entry.Id, entry.Path, RoleOf(roles[entry.Id.Value])))];
        LabelDirectory? directory = listing.UsesLabels ? new LabelDirectory(labels, systemLabels, labelDelimiter ?? folderDelimiter) : null;
        return new ListingResult(folders, directory, removed);
    }

    /// <summary>
    /// 清除這個帳號可以清除的孤兒：每個被同步的資料夾在這次執行中都至少成功處理過一次之後，清除成為孤兒的時間早於
    /// 「現在減 24 小時」與各資料夾最近一次成功的一輪的開始時間中最早者的郵件。背景優先級、分批，之後刪除不再被參照的內容檔案。
    /// 失敗只記錄，下一輪再試。
    /// </summary>
    private async Task SweepOrphansAsync()
    {
        if (_folders is not { Count: > 0 } folders)
        {
            return;
        }

        OrphanSweepDecision decision = OrphanSweep.Decide(Now, folders.Select(folder => StateOf(folder.Id).LastSuccessfulStart));
        if (decision.OrphanedBefore is not { } cutoff)
        {
            return;
        }

        int purged = 0;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                int limit = _purgeSizer.Next;
                long started = 0;
                ContentRelease release = await _deps.Writer.ExecuteAsync(
                    WritePriority.Background,
                    ChangeOrigin.Maintenance,
                    transaction =>
                    {
                        started = _time.GetTimestamp();
                        return _deps.Store.PurgeOrphans(transaction, _account, cutoff, limit);
                    },
                    CancellationToken.None);
                if (release.MessageCount > 0)
                {
                    _purgeSizer.Record(release.MessageCount, _time.GetElapsedTime(started));
                }

                purged += release.MessageCount;
                if (release.UnreferencedHashes.Count > 0)
                {
                    await _deps.Content.DeleteUnreferencedAsync(release.UnreferencedHashes.Select(ContentHash.Parse), _deps.ContentSources, _deps.Reader, _abort);
                }

                if (release.MessageCount < limit)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // 清除的失敗不影響同步，記錄後下一輪再試
        catch (Exception exception)
#pragma warning restore CA1031
        {
            OrphanSweepFailed(_logger, _account.Value, exception.GetType().Name);
        }

        if (purged > 0)
        {
            OrphansPurged(_logger, _account.Value, purged);
        }
    }

    /// <summary>在命令連線上執行排隊的下載（下載連線因連線數上限無法建立時）。</summary>
    private async Task RunCommandDownloadsAsync()
    {
        while (true)
        {
            DownloadWork? work;
            lock (_gate)
            {
                work = _commandDownloads.OrderBy(w => w.Priority).ThenBy(w => w.Sequence).FirstOrDefault();
                if (work is not null)
                {
                    _commandDownloads.Remove(work);
                }
            }

            if (work is null)
            {
                return;
            }

            ImapSession session = _command!;
            await work.RunAsync(session, _abort);
            _lastActivity = _time.GetTimestamp();
            if (!session.IsConnected)
            {
                throw new AccountFailureException(new MailError(MailErrorReason.ConnectionLost, "DOWNLOAD disconnected"), staleConnection: false);
            }
        }
    }

    /// <summary>需要時在 IDLE 的資料夾上啟動 IDLE 連線；伺服器沒有 IDLE 時改為輪詢。</summary>
    private void StartIdleIfNeeded()
    {
        if (_idle is not null || _pollInsteadOfIdle || _settings is null || _command is null || IdleFolder() is not { } folder)
        {
            return;
        }

        if (!_command.Capabilities.Idle)
        {
            _pollInsteadOfIdle = true;
            _nextPollAt ??= Now + SyncRoundSchedule.QuickPollInterval;
            return;
        }

        _idle = new IdleWatcher(_account.Value, _settings, folder.Path, _deps.Sessions, _time, _deps.Random, _logger, QuickSyncRequested, IdleUnavailable);
        _idle.Start();
    }

    /// <summary>IDLE 的資料夾：收件匣；使用標籤的帳號為所有郵件。</summary>
    private SyncFolder? IdleFolder() =>
        _folders?.FirstOrDefault(folder => folder.Role == (_labels is null ? CollectionRole.Inbox : CollectionRole.All));

    private SyncFolder? FolderByPath(string path) => _folders?.FirstOrDefault(folder => string.Equals(folder.Path, path, StringComparison.Ordinal));

    private FolderSyncState StateOf(FolderId folder)
    {
        if (!_folderStates.TryGetValue(folder, out FolderSyncState? state))
        {
            state = new FolderSyncState();
            _folderStates[folder] = state;
        }

        return state;
    }

    private static CollectionRole RoleOf(string role) =>
        Enum.GetValues<CollectionRole>().FirstOrDefault(value => MailSql.Name(value) == role, CollectionRole.General);

    /// <summary>列出資料夾寫入的結果。</summary>
    private sealed record ListingResult(IReadOnlyList<SyncFolder> Folders, LabelDirectory? Labels, IReadOnlyList<FolderId> Removed);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Account {AccountId}: listed {FolderCount} synced folder(s), removed {RemovedCount} collection(s)")]
    private static partial void FoldersListed(ILogger logger, long accountId, int folderCount, int removedCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: purged {Count} orphaned message(s)")]
    private static partial void OrphansPurged(ILogger logger, long accountId, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Account {AccountId}: purging orphaned messages failed ({ErrorKind}); it is retried after the next round")]
    private static partial void OrphanSweepFailed(ILogger logger, long accountId, string errorKind);
}

/// <summary>一個被同步的資料夾。</summary>
/// <param name="Id">資料夾的識別碼。</param>
/// <param name="Path">伺服器上的路徑。</param>
/// <param name="Role">儲存中的角色。</param>
internal sealed record SyncFolder(FolderId Id, string Path, CollectionRole Role)
{
    /// <summary>規劃器排列順序用的資料夾；使用標籤的帳號的所有郵件以一般傳入。</summary>
    public SyncedFolder Scheduled => new(Id, Role switch
    {
        CollectionRole.Inbox => FolderRole.Inbox,
        CollectionRole.Sent => FolderRole.Sent,
        CollectionRole.Drafts => FolderRole.Drafts,
        CollectionRole.Archive => FolderRole.Archive,
        CollectionRole.Junk => FolderRole.Junk,
        CollectionRole.Trash => FolderRole.Trash,
        _ => FolderRole.General,
    }, Path);
}

/// <summary>一個資料夾只在記憶體中的同步狀態。</summary>
internal sealed class FolderSyncState
{
    /// <summary>規劃器的掃描時間等；每次得到新的一輪都以它的值取代。</summary>
    public FolderScanMemory? Memory { get; set; }

    /// <summary>這次執行中最近一次成功的完整一輪的開始時間；孤兒清除的時間界線。</summary>
    public DateTimeOffset? LastSuccessfulStart { get; set; }

    /// <summary>連續失敗的次數；大於 0 時資料夾列為無法同步。</summary>
    public int Failures { get; set; }

    /// <summary>下一次嘗試的時間；使用者的立即同步不受它限制。</summary>
    public DateTimeOffset? RetryAt { get; set; }
}
