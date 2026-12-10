using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Contacts.Storage;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Sync;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Contacts.Sync;

/// <summary>通訊錄同步的相依。</summary>
public sealed record ContactSyncDependencies
{
    /// <summary>唯讀的資料庫讀取。</summary>
    public required IStorageReader Reader { get; init; }

    /// <summary>寫入者。</summary>
    public required IStorageWriter Writer { get; init; }

    /// <summary>帳號的變更（停用、移除）。</summary>
    public required IChangeSetFeed Changes { get; init; }

    /// <summary>帳號的連線設定。</summary>
    public required IAccountSettingsStore Settings { get; init; }

    /// <summary>通訊錄的供應者。</summary>
    public required IReadOnlyList<IAddressBookProvider> Providers { get; init; }

    /// <summary>聯絡人（寫入之後通知清單、收到新的待送出變更、在這台電腦重新建立）。</summary>
    public required StorageContactBook Contacts { get; init; }

    /// <summary>網路可用性的變化。</summary>
    public required INetworkAvailability Network { get; init; }

    /// <summary>時間與等待。</summary>
    public required TimeProvider Time { get; init; }

    /// <summary>日誌。</summary>
    public required ILoggerFactory Loggers { get; init; }

    /// <summary>還原後的暫停；沒有時不檢查。</summary>
    public IRestoreHold? RestoreHold { get; init; }

    /// <summary>退避的亂數（0 以上、小於 1）；沒有時是共用的亂數。</summary>
    public Func<double>? Random { get; init; }
}

/// <summary>
/// 通訊錄的同步：每個開啟同步的帳號一個依序的迴圈（不與郵件同步共用執行者），以及開啟、關閉、狀態與需要處理的變更。
/// 應用程式啟動（資料庫移轉之後）時開始，結束時停止。還原後的暫停期間不啟動任何迴圈（不同步、不送出），解除時開始；
/// 帳號停用時停止（資料保留），帳號被移除時停止（資料由移除帳號的交易刪除）。
/// </summary>
/// <remarks>
/// <para>
/// 時機：開始時立即、之後每 <see cref="ContactSyncLimits.Interval"/>；使用者立即同步、開啟聯絡人檢視而上次同步超過
/// <see cref="ContactSyncLimits.StaleOnView"/>、網路恢復與系統從睡眠恢復、有新的待送出變更時提早開始一輪。
/// </para>
/// <para>
/// 錯誤：網路與伺服器的暫時錯誤依郵件同步的帳號退避重試（<c>Retry-After</c> 優先，最多 <see cref="ContactSyncLimits.MaxRetryAfter"/>），
/// 連續 <see cref="ContactSyncLimits.FailuresBeforeAttention"/> 次之後列為需要處理；帳密被拒時等 30 秒、再等 120 秒各重試一次，
/// 之後需要重新登入（只影響通訊錄）；其他錯誤（找不到服務、憑證不受信任、需要確認主機等）列為需要處理，
/// 需要使用者處理的不自動重試，其他的在下一個間隔再試。網路恢復、系統恢復與立即同步重設退避。
/// </para>
/// </remarks>
public sealed partial class ContactSyncCoordinator : IContactSync, IAccountCredentialsListener, IHostedService, IAsyncDisposable
{
    private static readonly TimeSpan[] CredentialRetries = [TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(120)];

    private readonly ContactSyncDependencies _deps;
    private readonly ContactSyncStore _store;
    private readonly AddressBookSynchronizer _synchronizer;
    private readonly ILogger _logger;
    private readonly Func<double> _random;
    private readonly Lock _gate = new();
    private readonly Dictionary<AccountId, Loop> _loops = [];
    private readonly Dictionary<AccountId, ContactSyncStatus> _statuses = [];
    private readonly Dictionary<AccountId, SemaphoreSlim> _rounds = [];
    private readonly List<Action<ContactSyncStatus>> _handlers = [];
    private readonly List<IDisposable> _subscriptions = [];
    private bool _started;
    private bool _stopping;

    public ContactSyncCoordinator(ContactSyncDependencies dependencies)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        _deps = dependencies;
        _store = new ContactSyncStore(dependencies.Reader, dependencies.Writer, dependencies.Time, dependencies.Contacts.Culture);
        _logger = dependencies.Loggers.CreateLogger<ContactSyncCoordinator>();
        _synchronizer = new AddressBookSynchronizer(_store, dependencies.Loggers.CreateLogger<AddressBookSynchronizer>(), dependencies.Contacts.NotifyChanged);
        _random = dependencies.Random ?? System.Random.Shared.NextDouble;
    }

    public event EventHandler? ProblemsChanged;

    public IReadOnlyList<ContactSyncStatus> Statuses
    {
        get
        {
            lock (_gate)
            {
                return [.. _statuses.Values.OrderBy(status => status.Account.Value)];
            }
        }
    }

    public ContactSyncStatus? StatusOf(AccountId account)
    {
        lock (_gate)
        {
            return _statuses.GetValueOrDefault(account);
        }
    }

    public IDisposable Subscribe(Action<ContactSyncStatus> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate)
        {
            _handlers.Add(handler);
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                _handlers.Remove(handler);
            }
        });
    }

    /// <summary>應用程式啟動：為每個開啟同步的帳號開始迴圈。必須在資料庫移轉之後呼叫。</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
            if (_deps.RestoreHold is { } hold)
            {
                _subscriptions.Add(hold.Subscribe(state => _ = EvaluateAllAsync()));
            }

            _subscriptions.Add(_deps.Network.Subscribe(available =>
            {
                if (available)
                {
                    WakeAll(resetBackoff: true, onlyStale: false);
                }
            }));
            _subscriptions.Add(_deps.Changes.Subscribe(OnChanges));
            _deps.Contacts.ChangesQueued += OnChangesQueued;
        }

        await EvaluateAllAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>結束應用程式：停止所有迴圈並等待它們結束。</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        List<Loop> loops;
        lock (_gate)
        {
            _stopping = true;
            foreach (IDisposable subscription in _subscriptions)
            {
                subscription.Dispose();
            }

            _subscriptions.Clear();
            _deps.Contacts.ChangesQueued -= OnChangesQueued;
            loops = [.. _loops.Values];
            _loops.Clear();
        }

        foreach (Loop loop in loops)
        {
            await loop.StopAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);

    public Task<ContactSyncSettings?> GetSettingsAsync(AccountId account, CancellationToken cancellationToken = default) =>
        _store.ReadAsync((connection, transaction) => ContactSyncStore.Account(connection, transaction, account.Value)?.Settings, cancellationToken);

    public async Task<ContactSyncEnableResult> EnableAsync(AccountId account, ContactSyncEnableRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ContactAccountRow row = await _store.AccountAsync(account, cancellationToken).ConfigureAwait(false) ?? throw new KeyNotFoundException($"Account {account.Value} does not exist.");

        // 還原後的暫停期間不連線：探索也會送出帳密與請求，所以在讀取連線設定之前就停下，設定維持原狀
        if (_deps.RestoreHold?.IsHeld == true)
        {
            EnableHeld(_logger, account.Value);
            return new ContactSyncEnableResult(ContactSyncEnableOutcome.PausedAfterRestore);
        }

        ContactSyncSettings settings = row.Settings with { UserUrl = request.Url ?? row.Settings.UserUrl, ConfirmedHost = request.ConfirmedHost ?? row.Settings.ConfirmedHost };
        ContactSyncEnableRequest effective = request with { Url = settings.UserUrl, ConfirmedHost = settings.ConfirmedHost };
        (ContactSyncAccount? context, IAddressBookProvider? provider, ContactSyncFailure failure) = await ContextAsync(row, settings, cancellationToken).ConfigureAwait(false);
        if (context is null || provider is null)
        {
            EnableFailed(_logger, account.Value, failure);
            return new ContactSyncEnableResult(ContactSyncEnableOutcome.Failed) { Failure = failure };
        }

        ContactServiceDiscovery discovery;
        try
        {
            discovery = await provider.DiscoverAsync(context, effective, cancellationToken).ConfigureAwait(false);
        }
        catch (ContactSyncException ex)
        {
            EnableFailed(_logger, account.Value, ex.Failure);
            return ex.Failure == ContactSyncFailure.HostConfirmationRequired
                ? new ContactSyncEnableResult(ContactSyncEnableOutcome.HostConfirmationRequired) { Failure = ex.Failure, Host = ex.Host }
                : new ContactSyncEnableResult(ContactSyncEnableOutcome.Failed) { Failure = ex.Failure };
        }

        ContactSyncSettings enabled = settings with { Enabled = true, ServiceUrl = discovery.ServiceUrl };
        bool stored = await _store.WriteAsync(
            (connection, transaction) =>
            {
                if (ContactSyncStore.Account(connection, transaction, account.Value) is null)
                {
                    return false;
                }

                ContactSyncStore.SaveSettings(connection, transaction, account.Value, enabled);
                _store.Reconcile(connection, transaction, account.Value, discovery.AddressBooks, provider.Source);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        if (!stored)
        {
            throw new KeyNotFoundException($"Account {account.Value} does not exist.");
        }

        Enabled(_logger, account.Value, discovery.AddressBooks.Count);
        _deps.Contacts.NotifyChanged();
        await EvaluateAsync(account, cancellationToken).ConfigureAwait(false);
        Wake(account, resetBackoff: true);
        return new ContactSyncEnableResult(ContactSyncEnableOutcome.Enabled) { AddressBooks = discovery.AddressBooks.Count };
    }

    /// <summary>
    /// 保存帳號已授予的 OAuth 範圍（帳號設定中通訊錄的區段，其他欄位不變），供 OAuth 的漸進同意在取得授權之後呼叫。
    /// </summary>
    /// <returns>帳號不存在時為 <see langword="false"/>。</returns>
    public Task<bool> SetGrantedScopesAsync(AccountId account, IReadOnlyList<string> scopes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        string[] granted = [.. scopes.Where(scope => !string.IsNullOrWhiteSpace(scope)).Distinct(StringComparer.Ordinal)];
        return _store.WriteAsync(
            (connection, transaction) =>
            {
                if (ContactSyncStore.Account(connection, transaction, account.Value) is not { } row)
                {
                    return false;
                }

                ContactSyncStore.SaveSettings(connection, transaction, account.Value, row.Settings with { GrantedScopes = granted });
                return true;
            },
            cancellationToken);
    }

    public Task<ContactSyncDisableImpact> GetDisableImpactAsync(AccountId account, CancellationToken cancellationToken = default) =>
        _store.ReadAsync(
            (connection, transaction) => new ContactSyncDisableImpact(
                (int)(ContactRows.Scalar(connection, transaction, "SELECT count(*) FROM contact c JOIN address_book b ON b.id = c.address_book_id WHERE b.account_id = @account", ("@account", account.Value)) ?? 0),
                (int)(ContactRows.Scalar(
                    connection,
                    transaction,
                    $"SELECT count(*) FROM contact_change c JOIN address_book b ON b.id = c.address_book_id WHERE b.account_id = @account AND (c.attention_reason IS NULL OR c.attention_reason = '{ChangeStates.Conflict}')",
                    ("@account", account.Value)) ?? 0)),
            cancellationToken);

    public async Task DisableAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        await StopLoopAsync(account).ConfigureAwait(false);
        SemaphoreSlim round = RoundGate(account);
        await round.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.WriteAsync(
                (connection, transaction) =>
                {
                    if (ContactSyncStore.Account(connection, transaction, account.Value) is { } row)
                    {
                        ContactRows.Execute(connection, transaction, "DELETE FROM address_book WHERE account_id = @account", ("@account", account.Value));
                        ContactSyncStore.SaveSettings(connection, transaction, account.Value, row.Settings with { Enabled = false });
                    }

                    return true;
                },
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            round.Release();
        }

        Disabled(_logger, account.Value);
        lock (_gate)
        {
            _statuses.Remove(account);
        }

        Publish(new ContactSyncStatus(account, ContactSyncState.Off));
        _deps.Contacts.NotifyChanged();
        ProblemsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SyncNow(AccountId account) => Wake(account, resetBackoff: true);

    /// <summary>重新授權之後立即以新的帳密重試，解除帳密被拒的狀態。</summary>
    public void CredentialsReplaced(AccountId account) => SyncNow(account);

    public void ContactsViewOpened() => WakeAll(resetBackoff: false, onlyStale: true);

    public void SystemResumed() => WakeAll(resetBackoff: true, onlyStale: false);

    public void AcknowledgeRemovedAddressBooks(AccountId account) =>
        Update(account, status => status with { RemovedAddressBooks = [] });

    public Task<IReadOnlyList<ContactChangeProblem>> GetProblemsAsync(CancellationToken cancellationToken = default) =>
        _store.ReadAsync<IReadOnlyList<ContactChangeProblem>>(
            (connection, transaction) => [.. ContactRows.Attention(connection, transaction).Select(item => Problem(item.Change, item.Account))],
            cancellationToken);

    public async Task<bool> RetryAsync(ContactChangeId change, CancellationToken cancellationToken = default)
    {
        long? account = await _store.WriteAsync(
            (connection, transaction) => ContactRows.Change(connection, transaction, change.Value) is { AttentionReason: ChangeStates.Conflict } row
                && ContactRows.Execute(connection, transaction, $"UPDATE contact_change SET state = '{ChangeStates.Pending}', attention_reason = NULL, attempts = 0 WHERE id = @id", ("@id", row.Id)) > 0
                ? ContactRows.Book(connection, transaction, row.Book)?.Account
                : null,
            cancellationToken).ConfigureAwait(false);
        if (account is not { } id)
        {
            return false;
        }

        ProblemsChanged?.Invoke(this, EventArgs.Empty);
        Wake(new AccountId(id), resetBackoff: true);
        return true;
    }

    public async Task<bool> DiscardAsync(ContactChangeId change, CancellationToken cancellationToken = default)
    {
        bool discarded = await _store.WriteAsync((connection, transaction) => Discard(connection, transaction, change.Value), cancellationToken).ConfigureAwait(false);
        if (discarded)
        {
            _deps.Contacts.NotifyChanged();
            ProblemsChanged?.Invoke(this, EventArgs.Empty);
        }

        return discarded;
    }

    public async Task<ContactId?> RecreateOnThisComputerAsync(ContactChangeId change, CancellationToken cancellationToken = default)
    {
        long? created = await _store.WriteAsync(
            (connection, transaction) =>
            {
                if (ContactRows.Change(connection, transaction, change.Value) is not { AttentionReason: ChangeStates.NotFound, Kind: ChangeStates.Update } row
                    || ChangePayload.Read(row.Payload).AfterCard is not { } card)
                {
                    return (long?)null;
                }

                long id = _deps.Contacts.CopyToThisComputer(connection, transaction, card, _store.Now());
                ContactChangeQueue.Delete(connection, transaction, row.Id);
                return id;
            },
            cancellationToken).ConfigureAwait(false);
        if (created is not { } contact)
        {
            return null;
        }

        _deps.Contacts.NotifyChanged();
        ProblemsChanged?.Invoke(this, EventArgs.Empty);
        return new ContactId(contact);
    }

    /// <summary>
    /// 立即執行帳號的一輪同步（不經過迴圈的等待）並更新狀態；暫停、帳號停用或沒有開啟同步時不同步，只更新狀態。
    /// 迴圈與測試都經由它執行一輪；同一個帳號的兩輪不會同時執行。
    /// </summary>
    public async Task<ContactSyncStatus> SyncOnceAsync(AccountId account, CancellationToken cancellationToken)
    {
        SemaphoreSlim round = RoundGate(account);
        await round.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RunRoundAsync(account, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            round.Release();
        }
    }

    private async Task<ContactSyncStatus> RunRoundAsync(AccountId account, CancellationToken cancellationToken)
    {
        ContactAccountRow? row = await _store.AccountAsync(account, cancellationToken).ConfigureAwait(false);
        if (row is not { Settings.Enabled: true, Kind: "server" })
        {
            lock (_gate)
            {
                _statuses.Remove(account);
            }

            return new ContactSyncStatus(account, ContactSyncState.Off);
        }

        if (_deps.RestoreHold?.IsHeld == true || !row.Enabled)
        {
            return Update(account, status => status with
            {
                State = row.Enabled ? ContactSyncState.RestoreHeld : ContactSyncState.AccountDisabled,
                NextAttemptAt = null,
            });
        }

        Update(account, status => status with { State = ContactSyncState.Syncing });
        (ContactSyncAccount? context, IAddressBookProvider? provider, ContactSyncFailure unusable) = await ContextAsync(row, row.Settings, cancellationToken).ConfigureAwait(false);
        ContactSyncRound? result = null;
        ContactSyncException? failure = null;
        if (context is null || provider is null)
        {
            failure = new ContactSyncException(unusable);
        }
        else
        {
            try
            {
                await using IAddressBookSession session = await provider.OpenAsync(context, cancellationToken).ConfigureAwait(false);
                result = await _synchronizer.RunAsync(context, provider, session, cancellationToken).ConfigureAwait(false);
            }
            catch (ContactSyncException ex)
            {
                failure = ex;
            }
            catch (SqliteException ex)
            {
                if (await _store.AccountAsync(account, CancellationToken.None).ConfigureAwait(false) is not null)
                {
                    throw;
                }

                // 帳號在這一輪之中被移除：外鍵擋下了寫入，資料已由移除帳號的交易刪除
                AccountRemovedDuringRound(_logger, ex, account.Value);
                lock (_gate)
                {
                    _statuses.Remove(account);
                }

                return new ContactSyncStatus(account, ContactSyncState.Off);
            }
        }

        failure ??= result?.AddressBookFailure;
        int pending = await PendingCountAsync(account, cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = _deps.Time.GetUtcNow();
        ContactSyncStatus updated = Update(account, status => Next(status, now, failure, result, pending));
        if (result?.Removed.Count > 0 || failure is null)
        {
            ProblemsChanged?.Invoke(this, EventArgs.Empty);
        }

        RoundFinished(_logger, account.Value, updated.State, updated.Failure, pending);
        return updated;
    }

    /// <summary>一輪之後的狀態：成功、或依錯誤的種類決定退避與是否需要處理。</summary>
    private ContactSyncStatus Next(ContactSyncStatus status, DateTimeOffset now, ContactSyncException? failure, ContactSyncRound? round, int pending)
    {
        IReadOnlyList<RemovedAddressBook> removed = [.. status.RemovedAddressBooks, .. round?.Removed ?? []];
        if (failure is null)
        {
            return status with
            {
                State = ContactSyncState.Synced,
                LastCompletedAt = now,
                Failure = ContactSyncFailure.None,
                Host = null,
                ConsecutiveFailures = 0,
                NeedsAttention = false,
                NextAttemptAt = now + ContactSyncLimits.Interval,
                PendingChanges = pending,
                RemovedAddressBooks = removed,
            };
        }

        int failures = status.ConsecutiveFailures + 1;
        ContactSyncStatus failed = status with
        {
            Failure = failure.Failure,
            Host = failure.Host,
            ConsecutiveFailures = failures,
            PendingChanges = pending,
            RemovedAddressBooks = removed,
            LastCompletedAt = round is null ? status.LastCompletedAt : now,
        };
        if (failure.IsTransient)
        {
            TimeSpan delay = failure.RetryAfter is { } retryAfter
                ? retryAfter < TimeSpan.Zero ? TimeSpan.Zero : retryAfter > ContactSyncLimits.MaxRetryAfter ? ContactSyncLimits.MaxRetryAfter : retryAfter
                : SyncBackoff.Account(failures, _random());
            return failed with { State = ContactSyncState.Retrying, NextAttemptAt = now + delay, NeedsAttention = failures >= ContactSyncLimits.FailuresBeforeAttention };
        }

        if (failure.Failure == ContactSyncFailure.CredentialRejected)
        {
            int credential = status.Failure == ContactSyncFailure.CredentialRejected ? status.ConsecutiveFailures : 0;
            return credential < CredentialRetries.Length
                ? failed with { State = ContactSyncState.Retrying, NextAttemptAt = now + CredentialRetries[credential], NeedsAttention = false }
                : failed with { State = ContactSyncState.NeedsSignIn, NextAttemptAt = null, NeedsAttention = true };
        }

        // 需要使用者處理的錯誤不自動重試；其他的（伺服器的回應無法解讀、存取被拒等）在下一個間隔再試
        bool userAction = failure.Failure is ContactSyncFailure.HttpsRequired or ContactSyncFailure.OutsideOrigin or ContactSyncFailure.CertificateUntrusted
            or ContactSyncFailure.HostConfirmationRequired or ContactSyncFailure.AccountUnusable or ContactSyncFailure.NotSupported or ContactSyncFailure.ScopeNotGranted;
        return failed with
        {
            State = ContactSyncState.Failed,
            NeedsAttention = true,
            NextAttemptAt = userAction ? null : now + ContactSyncLimits.Interval,
        };
    }

    private async Task<(ContactSyncAccount? Context, IAddressBookProvider? Provider, ContactSyncFailure Failure)> ContextAsync(ContactAccountRow row, ContactSyncSettings settings, CancellationToken cancellationToken)
    {
        if (row.Kind != "server" || row.Provider is null)
        {
            return (null, null, ContactSyncFailure.NotSupported);
        }

        AccountSettingsReadResult connection = await _deps.Settings.ReadAsync(new AccountId(row.Id), cancellationToken).ConfigureAwait(false);
        if (!connection.IsLoaded)
        {
            return (null, null, ContactSyncFailure.AccountUnusable);
        }

        var context = new ContactSyncAccount(new AccountId(row.Id), row.Address, row.Provider, connection.Settings, settings);
        IAddressBookProvider? provider = _deps.Providers.FirstOrDefault(candidate => candidate.Supports(context));
        return provider is null ? (null, null, ContactSyncFailure.NotSupported) : (context, provider, ContactSyncFailure.None);
    }

    private Task<int> PendingCountAsync(AccountId account, CancellationToken cancellationToken) =>
        _store.ReadAsync(
            (connection, transaction) => (int)(ContactRows.Scalar(
                connection,
                transaction,
                $"SELECT count(*) FROM contact_change c JOIN address_book b ON b.id = c.address_book_id WHERE b.account_id = @account AND c.attention_reason IS NULL",
                ("@account", account.Value)) ?? 0),
            cancellationToken);

    private bool Discard(SqliteConnection connection, SqliteTransaction transaction, long id)
    {
        if (ContactRows.Change(connection, transaction, id) is not { State: ChangeStates.Attention } change)
        {
            return false;
        }

        ContactChangeQueue.Delete(connection, transaction, change.Id);
        if (change.AttentionReason != ChangeStates.Conflict)
        {
            return true;
        }

        // 還有效的意圖被放棄：本機的顯示回到伺服器的版本（加上其他還有效的變更）
        BookRow? book = ContactRows.Book(connection, transaction, change.Book);
        IAddressBookProvider? provider = book is null ? null : _deps.Providers.FirstOrDefault(candidate => candidate.Source == book.Source);
        if (change.Contact is { } contactId && ContactRows.Contact(connection, transaction, contactId) is { } contact)
        {
            if (change.Kind == ChangeStates.Delete)
            {
                ContactRows.Execute(connection, transaction, "UPDATE contact SET pending_delete = 0 WHERE id = @id", ("@id", contactId));
            }
            else if (contact.RemoteId is null)
            {
                ContactRows.Execute(connection, transaction, "DELETE FROM contact WHERE id = @id", ("@id", contactId));
            }
            else if (provider is not null)
            {
                ContactCard card = ContactSyncStore.Project(connection, transaction, contactId, provider.Parse(contact.RemoteId, contact.Raw).Card);
                ContactRows.SetCard(connection, transaction, contactId, card, _store.Culture, _store.Now());
            }
        }
        else if (change.Group is { } groupId && ContactRows.Group(connection, transaction, groupId) is { } group)
        {
            if (change.Kind == ChangeStates.GroupDelete)
            {
                ContactRows.Execute(connection, transaction, "UPDATE contact_group SET pending_delete = 0 WHERE id = @id", ("@id", groupId));
            }
            else if (group.Raw is null)
            {
                ContactRows.Execute(connection, transaction, "DELETE FROM contact_group WHERE id = @id", ("@id", groupId));
            }
            else if (provider is not null)
            {
                ParsedRemoteItem parsed = provider.Parse(group.RemoteId ?? string.Empty, group.Raw);
                ContactRows.Execute(connection, transaction, "UPDATE contact_group SET name = @name WHERE id = @id", ("@name", ContactSyncStore.ProjectName(connection, transaction, groupId, parsed.Card.DisplayName)), ("@id", groupId));
                ContactSyncStore.RebuildMembers(connection, transaction, group, parsed);
            }
        }

        return true;
    }

    private static ContactChangeProblem Problem(ChangeRow change, long account)
    {
        (int? status, string? condition) = ParseError(change.LastError);
        return new ContactChangeProblem(
            new ContactChangeId(change.Id),
            new AccountId(account),
            new AddressBookId(change.Book),
            change.AttentionReason switch
            {
                ChangeStates.Conflict => ContactChangeProblemKind.Conflict,
                ChangeStates.NotFound => ContactChangeProblemKind.DeletedOnServer,
                _ => ContactChangeProblemKind.Rejected,
            },
            change.Title,
            DateTimeOffset.FromUnixTimeMilliseconds(change.CreatedAt))
        {
            IsGroup = change.Kind.StartsWith("group", StringComparison.Ordinal),
            Contact = change.Contact is { } contact ? new ContactId(contact) : null,
            StatusCode = status,
            Condition = condition,
            CanRecreate = change.AttentionReason == ChangeStates.NotFound && change.Kind == ChangeStates.Update,
        };
    }

    private static (int? Status, string? Condition) ParseError(string? error)
    {
        if (error is null)
        {
            return (null, null);
        }

        string[] parts = error.Split(':', 2);
        return int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int status)
            ? (status, parts.Length > 1 ? parts[1] : null)
            : (null, null);
    }

    private void OnChanges(ChangeSet changes)
    {
        foreach (AccountId account in changes.Accounts)
        {
            _ = EvaluateAsync(account);
        }
    }

    private void OnChangesQueued(AccountId account)
    {
        _ = RefreshPendingAsync(account);
        Wake(account, resetBackoff: false);
    }

    private async Task RefreshPendingAsync(AccountId account)
    {
        try
        {
            int pending = await PendingCountAsync(account, CancellationToken.None).ConfigureAwait(false);
            if (StatusOf(account) is not null)
            {
                Update(account, status => status with { PendingChanges = pending });
            }
        }
        catch (Exception ex) when (ex is SqliteException or ObjectDisposedException or InvalidOperationException)
        {
            EvaluationFailed(_logger, ex, account.Value);
        }
    }

    private async Task EvaluateAllAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            foreach (ContactAccountRow row in await _store.SyncedAccountsAsync(cancellationToken).ConfigureAwait(false))
            {
                await EvaluateAsync(new AccountId(row.Id), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is SqliteException or ObjectDisposedException or InvalidOperationException)
        {
            EvaluationFailed(_logger, ex, 0);
        }
    }

    /// <summary>
    /// 依帳號目前的狀態開始或停止它的迴圈：開啟同步、帳號啟用而且沒有暫停時執行，否則停止並發布原因。
    /// 由背景的通知呼叫時沒有人等待結果，所以讀取失敗（例如結束時資料庫已關閉）只記錄。
    /// </summary>
    private async Task EvaluateAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        try
        {
            await EvaluateCoreAsync(account, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SqliteException or ObjectDisposedException or InvalidOperationException)
        {
            EvaluationFailed(_logger, ex, account.Value);
        }
    }

    private async Task EvaluateCoreAsync(AccountId account, CancellationToken cancellationToken)
    {
        ContactAccountRow? row = await _store.AccountAsync(account, cancellationToken).ConfigureAwait(false);

        bool synced = row is { Settings.Enabled: true, Kind: "server" };
        bool run = synced && row!.Enabled && _deps.RestoreHold?.IsHeld != true;
        if (!run)
        {
            await StopLoopAsync(account).ConfigureAwait(false);
            if (!synced)
            {
                bool had;
                lock (_gate)
                {
                    had = _statuses.Remove(account);
                }

                if (had)
                {
                    Publish(new ContactSyncStatus(account, ContactSyncState.Off));
                }
            }
            else
            {
                Update(account, status => status with
                {
                    State = row!.Enabled ? ContactSyncState.RestoreHeld : ContactSyncState.AccountDisabled,
                    NextAttemptAt = null,
                });
            }

            return;
        }

        int pending = await PendingCountAsync(account, cancellationToken).ConfigureAwait(false);
        DateTimeOffset? lastSynced = await _store.ReadAsync(
            (connection, transaction) => ContactRows.Scalar(connection, transaction, "SELECT max(last_synced_at) FROM address_book WHERE account_id = @account", ("@account", account.Value)) is { } at
                ? DateTimeOffset.FromUnixTimeMilliseconds(at)
                : (DateTimeOffset?)null,
            cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            _statuses.TryAdd(account, new ContactSyncStatus(account, ContactSyncState.Synced) { LastCompletedAt = lastSynced, PendingChanges = pending });

            // 主機服務開始之前（以及停止之後）不執行迴圈：開啟同步只建立通訊錄，第一輪在開始時執行
            if (!_started || _stopping || _loops.ContainsKey(account))
            {
                return;
            }

            var loop = new Loop(account);
            _loops[account] = loop;
            loop.Task = Task.Run(() => RunLoopAsync(loop), CancellationToken.None);
        }

        Publish(StatusOf(account)!);
    }

    private async Task StopLoopAsync(AccountId account)
    {
        Loop? loop;
        lock (_gate)
        {
            _loops.Remove(account, out loop);
        }

        if (loop is not null)
        {
            await loop.StopAsync().ConfigureAwait(false);
        }
    }

    /// <summary>帳號的迴圈：開始時立即一輪，之後等到下一次的時間或被喚醒。</summary>
    private async Task RunLoopAsync(Loop loop)
    {
        CancellationToken stop = loop.Stop.Token;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                ContactSyncStatus status = await SyncOnceAsync(loop.Account, stop).ConfigureAwait(false);
                if (status.State is ContactSyncState.Off or ContactSyncState.AccountDisabled or ContactSyncState.RestoreHeld)
                {
                    return;
                }

                await loop.WaitAsync(status.NextAttemptAt, _deps.Time, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // 不預期的錯誤：記錄後以退避的上限等待，迴圈不結束
                LoopFailed(_logger, ex, loop.Account.Value);
                try
                {
                    await loop.WaitAsync(_deps.Time.GetUtcNow() + SyncBackoff.AccountCeiling, _deps.Time, stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }

    private void Wake(AccountId account, bool resetBackoff)
    {
        Loop? loop;
        lock (_gate)
        {
            loop = _loops.GetValueOrDefault(account);
        }

        if (resetBackoff)
        {
            Update(account, status => status with { ConsecutiveFailures = 0 }, publish: false);
        }

        loop?.Wake();
    }

    private void WakeAll(bool resetBackoff, bool onlyStale)
    {
        List<AccountId> accounts;
        lock (_gate)
        {
            accounts = [.. _loops.Keys];
        }

        DateTimeOffset now = _deps.Time.GetUtcNow();
        foreach (AccountId account in accounts)
        {
            if (onlyStale && StatusOf(account) is { LastCompletedAt: { } last } && now - last <= ContactSyncLimits.StaleOnView)
            {
                continue;
            }

            Wake(account, resetBackoff);
        }
    }

    private SemaphoreSlim RoundGate(AccountId account)
    {
        lock (_gate)
        {
            if (!_rounds.TryGetValue(account, out SemaphoreSlim? round))
            {
                round = new SemaphoreSlim(1, 1);
                _rounds[account] = round;
            }

            return round;
        }
    }

    private ContactSyncStatus Update(AccountId account, Func<ContactSyncStatus, ContactSyncStatus> change, bool publish = true)
    {
        ContactSyncStatus updated;
        lock (_gate)
        {
            if (!_statuses.TryGetValue(account, out ContactSyncStatus? current))
            {
                if (!publish)
                {
                    return new ContactSyncStatus(account, ContactSyncState.Off);
                }

                current = new ContactSyncStatus(account, ContactSyncState.Synced);
            }

            updated = change(current);
            _statuses[account] = updated;
        }

        if (publish)
        {
            Publish(updated);
        }

        return updated;
    }

    private void Publish(ContactSyncStatus status)
    {
        Action<ContactSyncStatus>[] handlers;
        lock (_gate)
        {
            handlers = [.. _handlers];
        }

        foreach (Action<ContactSyncStatus> handler in handlers)
        {
            try
            {
                handler(status);
            }
            catch (Exception ex)
            {
                HandlerFailed(_logger, ex, status.Account.Value);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Contact sync for account {AccountId} was enabled with {AddressBooks} address books")]
    private static partial void Enabled(ILogger logger, long accountId, int addressBooks);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Contact sync for account {AccountId} could not be enabled: {Failure}")]
    private static partial void EnableFailed(ILogger logger, long accountId, ContactSyncFailure failure);

    [LoggerMessage(Level = LogLevel.Information, Message = "Contact sync for account {AccountId} was not enabled because the restored profile is paused")]
    private static partial void EnableHeld(ILogger logger, long accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Contact sync for account {AccountId} was disabled and its address books were removed")]
    private static partial void Disabled(ILogger logger, long accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Contact sync round for account {AccountId} finished as {State} ({Failure}); {Pending} changes pending")]
    private static partial void RoundFinished(ILogger logger, long accountId, ContactSyncState state, ContactSyncFailure failure, int pending);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} was removed during a contact sync round")]
    private static partial void AccountRemovedDuringRound(ILogger logger, Exception exception, long accountId);

    [LoggerMessage(Level = LogLevel.Error, Message = "The contact sync loop of account {AccountId} failed unexpectedly")]
    private static partial void LoopFailed(ILogger logger, Exception exception, long accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Evaluating contact sync for account {AccountId} failed")]
    private static partial void EvaluationFailed(ILogger logger, Exception exception, long accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A contact sync status handler for account {AccountId} failed")]
    private static partial void HandlerFailed(ILogger logger, Exception exception, long accountId);

    /// <summary>一個帳號的迴圈：停止的取消與喚醒的訊號。</summary>
    private sealed class Loop(AccountId account)
    {
        private readonly Lock _gate = new();
        private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public AccountId Account { get; } = account;

        public CancellationTokenSource Stop { get; } = new();

        public Task Task { get; set; } = Task.CompletedTask;

        public void Wake()
        {
            lock (_gate)
            {
                _wake.TrySetResult();
            }
        }

        /// <summary>等到 <paramref name="due"/>（沒有時一直等）或被喚醒。</summary>
        public async Task WaitAsync(DateTimeOffset? due, TimeProvider time, CancellationToken cancellationToken)
        {
            Task wake;
            lock (_gate)
            {
                if (_wake.Task.IsCompleted)
                {
                    _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    return;
                }

                wake = _wake.Task;
            }

            TimeSpan delay = due is { } at ? at - time.GetUtcNow() : Timeout.InfiniteTimeSpan;
            if (delay != Timeout.InfiniteTimeSpan && delay <= TimeSpan.Zero)
            {
                return;
            }

            await Task.WhenAny(wake, Task.Delay(delay, time, cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_wake.Task.IsCompleted)
                {
                    _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
        }

        public async Task StopAsync()
        {
            await Stop.CancelAsync().ConfigureAwait(false);
            try
            {
                await Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 停止時取消進行中的一輪是預期的
            }

            Stop.Dispose();
        }
    }

    private sealed class Subscription(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
