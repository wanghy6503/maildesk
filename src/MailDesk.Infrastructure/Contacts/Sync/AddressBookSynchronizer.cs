using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Contacts.Sync;

/// <summary>一輪同步的結果。</summary>
/// <param name="Removed">在伺服器消失、還有變更被捨棄的通訊錄。</param>
/// <param name="AddressBookFailure">某一本通訊錄的不會自動重試的錯誤（其他通訊錄照常同步）；沒有時為 <see langword="null"/>。</param>
internal sealed record ContactSyncRound(IReadOnlyList<RemovedAddressBook> Removed, ContactSyncException? AddressBookFailure);

/// <summary>
/// 一個帳號的一輪同步：比對通訊錄的新增與消失，之後每本通訊錄先依建立的順序送出待送出的變更，再取得伺服器的變更。
/// </summary>
/// <remarks>
/// <para>
/// 先送出再取得：使用者的修改不必等完整的拉取，送出成功時記下的新版本與 ETag 讓之後的拉取略過自己寫入的項目；
/// 伺服器在這之間的改變以版本衝突發現，在讀回的新版本上重新套用同一個意圖，所以順序不影響結果。
/// </para>
/// <para>
/// 送出（同一本通訊錄依建立的順序，同一個對象同時最多一筆送出中）：成功時以讀回的版本更新原文；版本衝突時讀回、重新套用、再送一次，
/// 仍然衝突時留到下一輪（連續 <see cref="ContactSyncLimits.ConflictRoundsBeforeAttention"/> 輪時列入需要處理）；對象已不存在時修改放棄、刪除視為完成；
/// 被拒絕時放棄並回到伺服器的版本。暫時的錯誤與帳密被拒停止這一輪（變更保留）。對象有需要處理的變更時，它之後的變更不送出。
/// </para>
/// <para>
/// 拉取：新增與改變的項目分批讀取，每批一個交易；消失的在本機刪除；全部寫入之後才保存新的權杖與 <c>getctag</c>。
/// 一本通訊錄不會自動重試的錯誤不影響其他通訊錄；集合已不存在時在本機刪除那本通訊錄。
/// </para>
/// </remarks>
internal sealed partial class AddressBookSynchronizer
{
    private readonly ContactSyncStore _store;
    private readonly ILogger _logger;
    private readonly Action _changed;

    /// <param name="store">資料庫的讀寫。</param>
    /// <param name="logger">日誌（只記錄識別碼、步驟、狀態碼與數量）。</param>
    /// <param name="changed">本機的聯絡人改變之後呼叫（通知清單）。</param>
    public AddressBookSynchronizer(ContactSyncStore store, ILogger logger, Action changed)
    {
        _store = store;
        _logger = logger;
        _changed = changed;
    }

    /// <exception cref="ContactSyncException">暫時的錯誤、帳密被拒，或列出通訊錄失敗。</exception>
    public async Task<ContactSyncRound> RunAsync(ContactSyncAccount account, IAddressBookProvider provider, IAddressBookSession session, CancellationToken cancellationToken)
    {
        long accountId = account.Id.Value;
        await _store.ResetSendingAsync(accountId, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<RemoteAddressBook> remote = await session.ListAddressBooksAsync(cancellationToken).ConfigureAwait(false);
        List<RemovedAddressBook>? removed = await _store.WriteAsync(
            (connection, transaction) => ContactSyncStore.Account(connection, transaction, accountId) is { Settings.Enabled: true }
                ? _store.Reconcile(connection, transaction, accountId, remote, provider.Source)
                : null,
            cancellationToken).ConfigureAwait(false);
        if (removed is null)
        {
            // 這一輪之中關閉了同步或移除了帳號
            return new ContactSyncRound([], null);
        }

        _changed();
        List<BookRow> books = await _store.ReadAsync((connection, transaction) => ContactRows.Books(connection, transaction, _store.Culture, accountId), cancellationToken).ConfigureAwait(false);
        ContactSyncException? failure = null;
        foreach (BookRow book in books)
        {
            try
            {
                await SendAsync(provider, session, book, cancellationToken).ConfigureAwait(false);
                await PullAsync(provider, session, book, cancellationToken).ConfigureAwait(false);
            }
            catch (ContactSyncException ex) when (ex.AddressBookGone)
            {
                AddressBookVanished(_logger, accountId, book.Id);
                int discarded = await _store.WriteAsync(
                    (connection, transaction) =>
                    {
                        int count = (int)(ContactRows.Scalar(
                            connection,
                            transaction,
                            $"SELECT count(*) FROM contact_change WHERE address_book_id = @book AND (attention_reason IS NULL OR attention_reason = '{ChangeStates.Conflict}')",
                            ("@book", book.Id)) ?? 0);
                        ContactRows.Execute(connection, transaction, "DELETE FROM address_book WHERE id = @id", ("@id", book.Id));
                        return count;
                    },
                    cancellationToken).ConfigureAwait(false);
                if (discarded > 0)
                {
                    removed.Add(new RemovedAddressBook(book.Name, discarded, DateTimeOffset.FromUnixTimeMilliseconds(_store.Now())));
                }

                _changed();
            }
            catch (ContactSyncException ex) when (!ex.IsTransient && ex.Failure != ContactSyncFailure.CredentialRejected)
            {
                AddressBookFailed(_logger, accountId, book.Id, ex.Failure, ex.StatusCode);
                failure ??= ex;
            }
            catch (AddressBookGoneException)
            {
                // 通訊錄在這一輪之中被刪除（關閉同步或帳號被移除）：其他通訊錄照常
            }
        }

        return new ContactSyncRound(removed, failure);
    }

    private async Task SendAsync(IAddressBookProvider provider, IAddressBookSession session, BookRow book, CancellationToken cancellationToken)
    {
        if (book.ReadOnly != AddressBookReadOnlyReason.None)
        {
            int rejected = await _store.WriteAsync((connection, transaction) => RejectAll(connection, transaction, book, provider), cancellationToken).ConfigureAwait(false);
            if (rejected > 0)
            {
                ChangesRejectedAsReadOnly(_logger, book.Id, rejected);
                _changed();
            }

            return;
        }

        var blocked = new HashSet<string>(StringComparer.Ordinal);
        int sent = 0;
        while (await _store.ReadAsync((connection, transaction) => Next(connection, transaction, book.Id, blocked), cancellationToken).ConfigureAwait(false) is { } change)
        {
            if (!await SendOneAsync(provider, session, book, change, cancellationToken).ConfigureAwait(false))
            {
                blocked.Add(TargetKey(change));
            }

            sent++;
            _changed();
        }

        if (sent > 0)
        {
            ChangesSent(_logger, book.Id, sent);
        }
    }

    /// <summary>送出一筆變更；傳回 <see langword="false"/> 表示它還留著（衝突留到下一輪），同一個對象之後的變更這一輪不送。</summary>
    private async Task<bool> SendOneAsync(IAddressBookProvider provider, IAddressBookSession session, BookRow book, ChangeRow change, CancellationToken cancellationToken)
    {
        Prepared? prepared = await _store.WriteAsync((connection, transaction) => Prepare(connection, transaction, change.Id, provider, renameKey: false), cancellationToken).ConfigureAwait(false);
        if (prepared is null)
        {
            return true;
        }

        if (prepared.Intent is null)
        {
            return false;
        }

        RemoteResult result = await session.ApplyAsync(prepared.State, prepared.Intent, cancellationToken).ConfigureAwait(false);
        if (result.Outcome == RemoteOutcome.VersionConflict)
        {
            ChangeConflicted(_logger, book.Id, change.Id);
            result = await RetryAfterConflictAsync(provider, session, prepared, cancellationToken).ConfigureAwait(false);
        }

        ChangeSent(_logger, book.Id, change.Id, result.Outcome, result.StatusCode);
        bool done = await _store.WriteAsync((connection, transaction) => Finish(connection, transaction, change.Id, result, provider), cancellationToken).ConfigureAwait(false);
        if (result.Outcome is RemoteOutcome.Transient or RemoteOutcome.CredentialRejected)
        {
            throw new ContactSyncException(result.Failure is ContactSyncFailure.None ? ContactSyncFailure.ServerUnavailable : result.Failure)
            {
                StatusCode = result.StatusCode,
                RetryAfter = result.RetryAfter,
            };
        }

        return done;
    }

    /// <summary>版本衝突：新增換一個名稱，其他讀回伺服器的目前版本並寫入本機，再以它重新組成意圖送一次。</summary>
    private async Task<RemoteResult> RetryAfterConflictAsync(IAddressBookProvider provider, IAddressBookSession session, Prepared prepared, CancellationToken cancellationToken)
    {
        if (prepared.Target is { } target)
        {
            RemoteResult read = await session.GetAsync(prepared.State, target, cancellationToken).ConfigureAwait(false);
            if (read.Outcome != RemoteOutcome.Succeeded || read.Item is not { } item)
            {
                return read;
            }

            await _store.WriteAsync(
                (connection, transaction) =>
                {
                    if (ContactSyncStore.BookExists(connection, transaction, prepared.Book))
                    {
                        _store.WriteServerVersion(connection, transaction, prepared.Book, item, provider.Parse(item.Id, item.Content));
                    }

                    return true;
                },
                cancellationToken).ConfigureAwait(false);
        }

        Prepared? again = await _store.WriteAsync((connection, transaction) => Prepare(connection, transaction, prepared.Change, provider, renameKey: prepared.Target is null), cancellationToken).ConfigureAwait(false);
        return again?.Intent is { } intent
            ? await session.ApplyAsync(again.State, intent, cancellationToken).ConfigureAwait(false)
            : RemoteResult.Of(RemoteOutcome.VersionConflict);
    }

    private async Task PullAsync(IAddressBookProvider provider, IAddressBookSession session, BookRow book, CancellationToken cancellationToken)
    {
        (BookRow current, Dictionary<string, string> known) = await _store.ReadAsync(
            (connection, transaction) => (ContactRows.Book(connection, transaction, book.Id) ?? throw new AddressBookGoneException(), ContactSyncStore.KnownVersions(connection, transaction, book.Id)),
            cancellationToken).ConfigureAwait(false);
        RemoteAddressBookState state = State(current);
        RemoteChanges changes = await session.GetChangesAsync(state, known, cancellationToken).ConfigureAwait(false);
        int written = 0;
        if (changes.Changed.Count > 0)
        {
            await foreach (IReadOnlyList<RemoteItem> batch in session.FetchAsync(state, [.. changes.Changed.Select(member => member.Id)], cancellationToken).ConfigureAwait(false))
            {
                await _store.WriteAsync(
                    (connection, transaction) =>
                    {
                        EnsureBook(connection, transaction, book.Id);
                        foreach (RemoteItem item in batch)
                        {
                            if (item.Status == RemoteItemStatus.Missing)
                            {
                                ContactSyncStore.RemoveServerItem(connection, transaction, book.Id, item.Id);
                            }
                            else
                            {
                                _store.WriteServerVersion(connection, transaction, book.Id, item, provider.Parse(item.Id, item.Content));
                            }
                        }

                        return true;
                    },
                    cancellationToken).ConfigureAwait(false);
                written += batch.Count;
                _changed();
            }
        }

        await _store.WriteAsync(
            (connection, transaction) =>
            {
                EnsureBook(connection, transaction, book.Id);
                foreach (string id in changes.Removed)
                {
                    ContactSyncStore.RemoveServerItem(connection, transaction, book.Id, id);
                }

                _store.FinishPull(connection, transaction, ContactRows.Book(connection, transaction, book.Id)!, changes, provider.Parse);
                return true;
            },
            cancellationToken).ConfigureAwait(false);
        _changed();
        AddressBookPulled(_logger, book.Id, written, changes.Removed.Count);
    }

    private static void EnsureBook(SqliteConnection connection, SqliteTransaction transaction, long book)
    {
        if (!ContactSyncStore.BookExists(connection, transaction, book))
        {
            throw new AddressBookGoneException();
        }
    }

    private static RemoteAddressBookState State(BookRow book) => new(book.RemoteId!, book.SyncToken, book.CTag, book.Capabilities);

    private static string TargetKey(ChangeRow change) => change.Contact is { } contact ? "c" + contact : "g" + change.Group;

    /// <summary>下一筆可以送出的變更：等待中、對象沒有更早的需要處理的變更、這一輪沒有被擋下。</summary>
    private static ChangeRow? Next(SqliteConnection connection, SqliteTransaction transaction, long book, HashSet<string> blocked)
    {
        var waiting = new HashSet<string>(StringComparer.Ordinal);
        foreach (ChangeRow change in ContactRows.ChangesOfBook(connection, transaction, book).Where(change => change.IsLive))
        {
            string key = TargetKey(change);
            if (change.State == ChangeStates.Attention)
            {
                waiting.Add(key);
            }
            else if (!waiting.Contains(key) && !blocked.Contains(key))
            {
                return change;
            }
        }

        return null;
    }

    /// <summary>
    /// 把變更標為送出中並組成意圖。變更已不存在時為 <see langword="null"/>；意圖還不能送出（例如新增還沒完成）時 <see cref="Prepared.Intent"/> 為 <see langword="null"/>。
    /// 不需要伺服器的變更（對象從未送到伺服器）在這裡直接完成。
    /// </summary>
    private static Prepared? Prepare(SqliteConnection connection, SqliteTransaction transaction, long changeId, IAddressBookProvider provider, bool renameKey)
    {
        if (ContactRows.Change(connection, transaction, changeId) is not { AttentionReason: null } change || ContactRows.Book(connection, transaction, change.Book) is not { } book)
        {
            return null;
        }

        RemoteAddressBookState state = State(book);
        ChangePayload payload = ChangePayload.Read(change.Payload);
        if (renameKey && payload.ClientKey is not null)
        {
            // 新增的名稱已被其他資源使用：換一個新的穩定識別（也是新的 UID）
            payload.ClientKey = NewKey();
            ContactRows.Execute(connection, transaction, "UPDATE contact_change SET payload = @payload WHERE id = @id", ("@payload", payload.Write()), ("@id", change.Id));
            ContactRows.Execute(
                connection,
                transaction,
                change.Contact is not null ? "UPDATE contact SET uid = @uid WHERE id = @target" : "UPDATE contact_group SET uid = @uid WHERE id = @target",
                ("@uid", payload.ClientKey),
                ("@target", change.Contact ?? change.Group));
        }

        Prepared? prepared = PrepareIntent(connection, transaction, change, book, state, payload, provider);
        ContactRows.Execute(
            connection,
            transaction,
            "UPDATE contact_change SET state = @state WHERE id = @id",
            ("@state", prepared?.Intent is null ? ChangeStates.Pending : ChangeStates.Sending),
            ("@id", change.Id));
        return prepared;
    }

    private static Prepared? PrepareIntent(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ChangeRow change,
        BookRow book,
        RemoteAddressBookState state,
        ChangePayload payload,
        IAddressBookProvider provider)
    {
        if (change.Contact is { } contactId)
        {
            ContactRow contact = ContactRows.Contact(connection, transaction, contactId)!;
            if (change.Kind == ChangeStates.Create)
            {
                return new Prepared(change.Id, book.Id, state, null, new CreateContactIntent(payload.ClientKey!, contact.Card));
            }

            if (contact.RemoteId is null)
            {
                if (change.Kind == ChangeStates.Delete && !ContactRows.ChangesOf(connection, transaction, contactId, null).Any(other => other.Kind == ChangeStates.Create))
                {
                    ContactRows.Execute(connection, transaction, "DELETE FROM contact WHERE id = @id", ("@id", contactId));
                    return null;
                }

                return new Prepared(change.Id, book.Id, state, null, null);
            }

            var target = new RemoteVersion(contact.RemoteId, contact.ETag, contact.Raw);
            if (change.Kind == ChangeStates.Delete)
            {
                return new Prepared(change.Id, book.Id, state, contact.RemoteId, new DeleteContactIntent(target));
            }

            ContactCard confirmed = provider.Parse(contact.RemoteId, contact.Raw).Card;
            ContactCard after = payload.AfterCard is { } local ? confirmed.With(local, payload.ChangedFields) : confirmed;
            return new Prepared(change.Id, book.Id, state, contact.RemoteId, new UpdateContactIntent(target, confirmed, after));
        }

        GroupRow group = ContactRows.Group(connection, transaction, change.Group!.Value)!;
        if (change.Kind == ChangeStates.GroupCreate)
        {
            return new Prepared(change.Id, book.Id, state, null, new CreateGroupIntent(payload.ClientKey!, group.Name, MemberUids(connection, transaction, group.Id, null)));
        }

        if (group.RemoteId is null)
        {
            if (change.Kind == ChangeStates.GroupDelete && !ContactRows.ChangesOf(connection, transaction, null, group.Id).Any(other => other.Kind == ChangeStates.GroupCreate))
            {
                ContactRows.Execute(connection, transaction, "DELETE FROM contact_group WHERE id = @id", ("@id", group.Id));
                return null;
            }

            return new Prepared(change.Id, book.Id, state, null, null);
        }

        var groupTarget = new RemoteVersion(group.RemoteId, group.ETag, group.Raw);
        ContactIntent intent = change.Kind switch
        {
            ChangeStates.GroupRename => new RenameGroupIntent(groupTarget, payload.Name ?? group.Name),
            ChangeStates.GroupDelete => new DeleteGroupIntent(groupTarget),
            _ => new ChangeGroupMembersIntent(groupTarget, MemberUids(connection, transaction, null, payload.Add ?? []), MemberUids(connection, transaction, null, payload.Remove ?? [])),
        };
        return new Prepared(change.Id, book.Id, state, group.RemoteId, intent);
    }

    /// <summary>新的穩定識別：以密碼學等級的亂數產生的第 4 版 UUID（小寫）。</summary>
    private static string NewKey()
    {
        Span<byte> bytes = stackalloc byte[16];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true).ToString("D", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>群組顯示的成員（<paramref name="group"/>）或指定的聯絡人的 <c>UID</c>；沒有 <c>UID</c> 的聯絡人略過。</summary>
    private static List<string> MemberUids(SqliteConnection connection, SqliteTransaction transaction, long? group, IReadOnlyCollection<long>? contacts) =>
        group is { } g
            ? ContactRows.Query(
                connection,
                transaction,
                "SELECT c.uid FROM contact_group_member m JOIN contact c ON c.id = m.contact_id WHERE m.group_id = @group AND c.uid IS NOT NULL ORDER BY c.id",
                reader => reader.GetString(0),
                ("@group", g))
            : [.. contacts!.Select(id => ContactRows.Contact(connection, transaction, id)?.Uid).OfType<string>()];

    /// <summary>
    /// 依結果更新本機：成功時以伺服器的版本取代原文並刪除變更；不存在、被拒絕時放棄；衝突時計算輪數；暫時的錯誤回到等待。
    /// 傳回變更是否已不在佇列中（成功或放棄）。
    /// </summary>
    private bool Finish(SqliteConnection connection, SqliteTransaction transaction, long changeId, RemoteResult result, IAddressBookProvider provider)
    {
        if (ContactRows.Change(connection, transaction, changeId) is not { } change)
        {
            return true;
        }

        string error = result.StatusCode is { } status
            ? result.Condition is { } condition ? $"{status}:{condition}" : status.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : result.Outcome.ToString();
        switch (result.Outcome)
        {
            case RemoteOutcome.Succeeded:
                Succeeded(connection, transaction, change, result.Item, provider);
                return true;
            case RemoteOutcome.NotFound when change.Kind is ChangeStates.Delete or ChangeStates.GroupDelete:
                DeleteTarget(connection, transaction, change);
                return true;
            case RemoteOutcome.NotFound when change.Kind is ChangeStates.Update or ChangeStates.GroupRename or ChangeStates.GroupMembers:
                ContactCard? last = change.Contact is { } contact ? ContactRows.Contact(connection, transaction, contact)?.Card : null;
                ContactChangeQueue.Abandon(connection, transaction, change, ChangeStates.NotFound, error, last);

                // 放棄的變更已不指向對象，刪除對象不會連帶刪除它
                DeleteTarget(connection, transaction, change, keepChange: true);
                return true;
            case RemoteOutcome.NotFound or RemoteOutcome.Rejected:
                Reject(connection, transaction, change, error, provider);
                return true;
            case RemoteOutcome.VersionConflict:
                int attempts = change.Attempts + 1;
                ContactRows.Execute(
                    connection,
                    transaction,
                    attempts >= ContactSyncLimits.ConflictRoundsBeforeAttention
                        ? $"UPDATE contact_change SET state = '{ChangeStates.Attention}', attention_reason = '{ChangeStates.Conflict}', attempts = @attempts, last_error = @error WHERE id = @id"
                        : $"UPDATE contact_change SET state = '{ChangeStates.Pending}', attempts = @attempts, last_error = @error WHERE id = @id",
                    ("@attempts", attempts),
                    ("@error", error),
                    ("@id", change.Id));
                return false;
            default:
                ContactRows.Execute(connection, transaction, $"UPDATE contact_change SET state = '{ChangeStates.Pending}', last_error = @error WHERE id = @id", ("@error", error), ("@id", change.Id));
                return false;
        }
    }

    private void Succeeded(SqliteConnection connection, SqliteTransaction transaction, ChangeRow change, RemoteItem? item, IAddressBookProvider provider)
    {
        if (change.Kind is ChangeStates.Delete or ChangeStates.GroupDelete || item is null)
        {
            DeleteTarget(connection, transaction, change);
            return;
        }

        ContactChangeQueue.Delete(connection, transaction, change.Id);
        ParsedRemoteItem parsed = provider.Parse(item.Id, item.Content);
        long now = _store.Now();
        ContactRawFormat? format = item.Content is null ? null : parsed.Format;
        if (change.Contact is { } contactId && ContactRows.Contact(connection, transaction, contactId) is { } contact)
        {
            ContactCard card = parsed.Readable ? ContactSyncStore.Project(connection, transaction, contactId, parsed.Card) : parsed.Card;
            ContactRows.SetServerVersion(connection, transaction, contactId, item.Id, item.Version, item.Content, format, !parsed.Readable, parsed.Uid ?? contact.Uid, card, _store.Culture, now);
        }
        else if (change.Group is { } groupId && ContactRows.Group(connection, transaction, groupId) is { } group)
        {
            ContactRows.Execute(
                connection,
                transaction,
                "UPDATE contact_group SET remote_id = @remote, etag = @etag, raw = @raw, raw_format = @format, uid = @uid, name = @name, modified_at = @now WHERE id = @id",
                ("@remote", item.Id),
                ("@etag", item.Version),
                ("@raw", item.Content),
                ("@format", format is { } f ? RawFormats.Name(f) : null),
                ("@uid", parsed.Uid ?? group.Uid),
                ("@name", ContactSyncStore.ProjectName(connection, transaction, groupId, parsed.Card.DisplayName)),
                ("@now", now),
                ("@id", groupId));
            ContactSyncStore.RebuildMembers(connection, transaction, group, parsed);
        }
    }

    /// <summary>被拒絕（或新增時集合不存在）：放棄這筆變更並回到伺服器的版本。</summary>
    private void Reject(SqliteConnection connection, SqliteTransaction transaction, ChangeRow change, string error, IAddressBookProvider provider)
    {
        ContactRow? contact = change.Contact is { } c ? ContactRows.Contact(connection, transaction, c) : null;
        GroupRow? group = change.Group is { } g ? ContactRows.Group(connection, transaction, g) : null;
        ContactChangeQueue.Abandon(connection, transaction, change, ChangeStates.Rejected, error, contact?.Card);
        long now = _store.Now();
        switch (change.Kind)
        {
            case ChangeStates.Create when contact is not null:
                ContactRows.Execute(connection, transaction, "DELETE FROM contact WHERE id = @id", ("@id", contact.Id));
                break;
            case ChangeStates.GroupCreate when group is not null:
                ContactRows.Execute(connection, transaction, "DELETE FROM contact_group WHERE id = @id", ("@id", group.Id));
                break;
            case ChangeStates.Update when contact is { RemoteId: not null }:
                ContactCard card = ContactSyncStore.Project(connection, transaction, contact.Id, provider.Parse(contact.RemoteId, contact.Raw).Card);
                ContactRows.SetCard(connection, transaction, contact.Id, card, _store.Culture, now);
                break;
            case ChangeStates.Delete when contact is not null:
                ContactRows.Execute(connection, transaction, "UPDATE contact SET pending_delete = 0 WHERE id = @id", ("@id", contact.Id));
                break;
            case ChangeStates.GroupDelete when group is not null:
                ContactRows.Execute(connection, transaction, "UPDATE contact_group SET pending_delete = 0 WHERE id = @id", ("@id", group.Id));
                break;
            case ChangeStates.GroupRename or ChangeStates.GroupMembers when group is { Raw: not null }:
                ParsedRemoteItem parsed = provider.Parse(group.RemoteId ?? string.Empty, group.Raw);
                ContactRows.Execute(
                    connection,
                    transaction,
                    "UPDATE contact_group SET name = @name WHERE id = @id",
                    ("@name", ContactSyncStore.ProjectName(connection, transaction, group.Id, parsed.Card.DisplayName)),
                    ("@id", group.Id));
                ContactSyncStore.RebuildMembers(connection, transaction, group, parsed);
                break;
        }
    }

    /// <summary>通訊錄變為唯讀時，還有效的變更依「被拒絕」處理。</summary>
    private int RejectAll(SqliteConnection connection, SqliteTransaction transaction, BookRow book, IAddressBookProvider provider)
    {
        List<ChangeRow> live = [.. ContactRows.ChangesOfBook(connection, transaction, book.Id).Where(change => change.IsLive)];
        foreach (ChangeRow change in live)
        {
            if (ContactRows.Change(connection, transaction, change.Id) is { } current && current.IsLive)
            {
                Reject(connection, transaction, current, "read-only", provider);
            }
        }

        return live.Count;
    }

    private static void DeleteTarget(SqliteConnection connection, SqliteTransaction transaction, ChangeRow change, bool keepChange = false)
    {
        if (change.Contact is { } contact)
        {
            ContactRows.Execute(connection, transaction, "DELETE FROM contact WHERE id = @id", ("@id", contact));
        }
        else if (change.Group is { } group)
        {
            ContactRows.Execute(connection, transaction, "DELETE FROM contact_group WHERE id = @id", ("@id", group));
        }

        if (!keepChange)
        {
            ContactChangeQueue.Delete(connection, transaction, change.Id);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Address book {AddressBookId}: sent {Count} changes")]
    private static partial void ChangesSent(ILogger logger, long addressBookId, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Address book {AddressBookId}: change {ChangeId} finished as {Outcome} (HTTP {StatusCode})")]
    private static partial void ChangeSent(ILogger logger, long addressBookId, long changeId, RemoteOutcome outcome, int? statusCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Address book {AddressBookId}: change {ChangeId} hit a version conflict; reapplying it on the server version")]
    private static partial void ChangeConflicted(ILogger logger, long addressBookId, long changeId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Address book {AddressBookId} became read-only; {Count} unsent changes were rejected")]
    private static partial void ChangesRejectedAsReadOnly(ILogger logger, long addressBookId, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Address book {AddressBookId}: wrote {Written} items and removed {Removed}")]
    private static partial void AddressBookPulled(ILogger logger, long addressBookId, int written, int removed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {AccountId}: address book {AddressBookId} no longer exists on the server and was removed")]
    private static partial void AddressBookVanished(ILogger logger, long accountId, long addressBookId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {AccountId}: address book {AddressBookId} could not be synced ({Failure}, HTTP {StatusCode})")]
    private static partial void AddressBookFailed(ILogger logger, long accountId, long addressBookId, ContactSyncFailure failure, int? statusCode);

    /// <summary>組成的意圖。</summary>
    /// <param name="Change">變更。</param>
    /// <param name="Book">通訊錄。</param>
    /// <param name="State">通訊錄的狀態（供應者需要的）。</param>
    /// <param name="Target">對象在伺服器上的識別（新增沒有）。</param>
    /// <param name="Intent">意圖；還不能送出時為 <see langword="null"/>。</param>
    private sealed record Prepared(long Change, long Book, RemoteAddressBookState State, string? Target, ContactIntent? Intent);

    /// <summary>通訊錄在這一輪之中被刪除。</summary>
    private sealed class AddressBookGoneException : Exception
    {
        public AddressBookGoneException()
            : base("The address book was deleted during the sync round.")
        {
        }

        public AddressBookGoneException(string message)
            : base(message)
        {
        }

        public AddressBookGoneException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
