using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Operations;

namespace MailDesk.Infrastructure.Storage.Mail;

public sealed partial class MailStore
{
    /// <summary>
    /// 編輯中草稿的本機草稿郵件與它的本機副本所在的集合：帳號草稿角色的集合（資料夾或標籤），沒有時是所有郵件檢視集合。
    /// 一個帳號最多一個草稿角色的集合（角色在帳號內唯一）。
    /// </summary>
    private const string LocalCopyColumns =
        "SELECT d.message_id, coalesce(c.id, v.id), coalesce(c.role, v.role) FROM draft d"
        + " JOIN folder v ON v.account_id = d.account_id AND v.kind = 'view' AND v.role = 'all_mail'"
        + " LEFT JOIN folder c ON c.account_id = d.account_id AND c.role = 'drafts'";

    private const string LocalCopiesByMessage =
        LocalCopyColumns + " WHERE d.state = 'editing' AND d.message_id IN (SELECT value FROM json_each(@ids))";

    private const string LocalCopiesByThread =
        LocalCopyColumns + " JOIN message m ON m.id = d.message_id WHERE d.state = 'editing' AND m.thread_id IN (SELECT value FROM json_each(@ids))";

    /// <summary>
    /// 這些郵件中，同一帳號有編輯中、已捨棄或已提交的草稿與它 Message-ID 相同的（以 Message-ID 的索引逐封查詢）。
    /// 已提交的草稿也算：倒數與延後寄送期間，伺服器上的同一份草稿才不會在清單中重新出現。
    /// </summary>
    private const string SharingMessageIdWithDraft =
        """
        SELECT m.id FROM message m
        WHERE m.id IN (SELECT value FROM json_each(@ids)) AND m.header_message_id IS NOT NULL
          AND EXISTS (SELECT 1 FROM draft d WHERE d.account_id = m.account_id AND d.header_message_id = m.header_message_id
                                              AND d.state IN ('editing', 'discarded', 'submitted'))
        """;

    /// <summary>
    /// 帳號本身的位址：帳號的位址與它所有寄件身分的位址。帳號身分的位址就是帳號的位址，聯集只是保險。
    /// </summary>
    private const string OwnAddresses =
        "SELECT address FROM account WHERE id = @account UNION SELECT address FROM identity WHERE account_id = @account";

    /// <summary>
    /// 在這個交易提交之前重算帳號的所有討論串。寄件身分新增、刪除或位址改變時呼叫：「帳號本身的位址」包含所有身分的位址，
    /// 討論串的寄件者與收件者彙總因此可能改變。重算在交易的參與者階段進行，所以呼叫的先後與身分的寫入無關。
    /// </summary>
    public void RecomputeAccountThreads(IWriteTransaction transaction, AccountId account)
    {
        MailTransactionState state = Begin(transaction);
        state.Threads.UnionWith(transaction.Query("SELECT id FROM thread WHERE account_id = @account", r => r.GetInt64(0), ("@account", account.Value)));
    }

    /// <summary>
    /// 先重算被動到的郵件的旗標、孤兒時間與是否被取代，再整列重算被動到的討論串與它的成員關係列，
    /// 以成員關係列的新舊差異更新集合的計數。重算完的郵件與討論串從待重算的集合中移除。
    /// </summary>
    private static void Recompute(IWriteTransaction transaction, MailTransactionState state)
    {
        if (state.Messages.Count > 0)
        {
            RecomputeMessages(transaction, state);
        }

        if (state.Threads.Count > 0)
        {
            RecomputeThreads(transaction, state);
        }
    }

    private static void RecomputeMessages(IWriteTransaction transaction, MailTransactionState state)
    {
        (string Name, object? Value) ids = ("@ids", MailSql.JsonArray(state.Messages));
        state.Messages.Clear();

        List<StoredMessageState> stored = transaction.Query(
            """
            SELECT id, thread_id, account_id, is_visible, is_unread, is_starred, is_draft, has_attachments, orphaned_at,
                   is_superseded, substr(identity_key, 1, 2) = 'd:'
            FROM message WHERE id IN (SELECT value FROM json_each(@ids))
            """,
            r => new StoredMessageState(
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetInt64(2),
                new MessageFlags(r.Boolean(3), r.Boolean(4), r.Boolean(5), r.Boolean(6), r.Boolean(7)),
                r.Int64OrNull(8),
                r.Boolean(9),
                r.Boolean(10)),
            ids);
        if (stored.Count == 0)
        {
            return;
        }

        Dictionary<long, ProjectedMessage> projected = OperationProjectionReader.ForMessages(transaction, ids);
        Dictionary<long, PlacementFacts> localCopies = LocalCopies(transaction, LocalCopiesByMessage, ids);
        HashSet<long> sharingDraftIds = [.. transaction.Query(SharingMessageIdWithDraft, r => r.GetInt64(0), ids)];
        HashSet<long> draftLabels = OperationProjectionReader.DraftLabels(transaction);
        HashSet<long> attachments = [.. transaction.Query(
            "SELECT message_id FROM message_part WHERE role = 'attachment' AND message_id IN (SELECT value FROM json_each(@ids))",
            r => r.GetInt64(0),
            ids)];

        foreach (StoredMessageState message in stored)
        {
            ProjectedMessage copies = projected.GetValueOrDefault(message.Id) ?? ProjectedMessage.Empty;

            // 編輯中草稿的本機草稿郵件另有一份本機副本，所以它存在、是草稿，永遠不是孤兒
            List<PlacementFacts> effective = localCopies.TryGetValue(message.Id, out PlacementFacts local)
                ? [.. copies.Copies, local]
                : copies.Copies;
            MessageFlags computed = MailRules.ComputeFlags(effective, copies.Labels.Overlaps(draftLabels), attachments.Contains(message.Id));
            bool superseded = MailRules.IsSuperseded(computed, message.IsLocalDraft, sharingDraftIds.Contains(message.Id));

            // 失去最後一份有效副本時記錄成為孤兒的時間，再次出現副本時清除
            long? orphaned = effective.Count > 0 ? null : message.OrphanedAt ?? Now(state);
            if (computed == message.Flags && orphaned == message.OrphanedAt && superseded == message.Superseded)
            {
                continue;
            }

            transaction.Execute(
                """
                UPDATE message SET is_visible = @visible, is_unread = @unread, is_starred = @starred, is_draft = @draft,
                                   has_attachments = @attachments, orphaned_at = @orphanedAt, is_superseded = @superseded
                WHERE id = @id
                """,
                ("@visible", computed.Visible),
                ("@unread", computed.Unread),
                ("@starred", computed.Starred),
                ("@draft", computed.Draft),
                ("@attachments", computed.HasAttachments),
                ("@orphanedAt", orphaned),
                ("@superseded", superseded),
                ("@id", message.Id));
            state.Threads.Add(message.Thread);
            if (computed != message.Flags || superseded != message.Superseded)
            {
                transaction.Changes.MessageChanged(new MessageId(message.Id), new ThreadId(message.Thread), new AccountId(message.Account));
            }
        }
    }

    /// <summary>以郵件或討論串選出的本機草稿郵件，與它的本機副本。</summary>
    private static Dictionary<long, PlacementFacts> LocalCopies(IWriteTransaction transaction, string sql, (string Name, object? Value) ids) =>
        transaction.Query(sql, r => (Message: r.GetInt64(0), Copy: MailRules.LocalCopy(r.GetInt64(1), r.GetString(2))), ids)
            .ToDictionary(row => row.Message, row => row.Copy);

    private static void RecomputeThreads(IWriteTransaction transaction, MailTransactionState state)
    {
        (string Name, object? Value) ids = ("@ids", MailSql.JsonArray(state.Threads));
        state.Threads.Clear();

        List<(long Id, long Account, ThreadSummaryRow Summary)> threads = transaction.Query(
            """
            SELECT id, account_id, subject, snippet, senders, recipients, message_count, unread_count, starred_count, draft_count, has_attachments
            FROM thread WHERE id IN (SELECT value FROM json_each(@ids))
            """,
            r => (r.GetInt64(0), r.GetInt64(1), new ThreadSummaryRow(
                r.GetString(2),
                r.StringOrNull(3),
                r.GetString(4),
                r.GetString(5),
                r.GetInt64(6),
                r.GetInt64(7),
                r.GetInt64(8),
                r.GetInt64(9),
                r.Boolean(10))),
            ids);
        if (threads.Count == 0)
        {
            return;
        }

        // 只有存在的郵件（有副本、沒有孤兒時間）計入討論串；被取代的伺服器副本存在但不計入
        List<(long Thread, ThreadMessage Message)> members = transaction.Query(
            """
            SELECT id, thread_id, received_at, subject, snippet, addresses, is_visible, is_unread, is_starred, is_draft, has_attachments
            FROM message WHERE thread_id IN (SELECT value FROM json_each(@ids)) AND orphaned_at IS NULL AND is_superseded = 0
            """,
            r =>
            {
                (List<EmailAddress> from, List<EmailAddress> to, List<EmailAddress> cc) = MailJson.Participants(r.GetString(5));
                return (r.GetInt64(1), new ThreadMessage(
                    r.GetInt64(0),
                    r.GetInt64(2),
                    r.GetString(3),
                    r.StringOrNull(4),
                    new MessageFlags(r.Boolean(6), r.Boolean(7), r.Boolean(8), r.Boolean(9), r.Boolean(10)),
                    from,
                    to,
                    cc));
            },
            ids);
        Dictionary<long, ThreadMessage> messages = members.ToDictionary(m => m.Message.Id, m => m.Message);
        ILookup<long, ThreadMessage> messagesByThread = members.ToLookup(m => m.Thread, m => m.Message);
        foreach ((long message, ProjectedMessage projected) in OperationProjectionReader.ForThreads(transaction, ids))
        {
            if (!messages.TryGetValue(message, out ThreadMessage? member))
            {
                continue;
            }

            member.Placements.AddRange(projected.Copies);
            member.Labels.AddRange(projected.Labels);
        }

        foreach ((long message, PlacementFacts local) in LocalCopies(transaction, LocalCopiesByThread, ids))
        {
            if (messages.TryGetValue(message, out ThreadMessage? member))
            {
                member.Placements.Add(local);
            }
        }

        Dictionary<long, Dictionary<long, MembershipRow>> before = transaction.Query(
                """
                SELECT thread_id, folder_id, message_count, unread_count, last_message_at, is_starred, has_attachments
                FROM thread_folder WHERE thread_id IN (SELECT value FROM json_each(@ids))
                """,
                r => (Thread: r.GetInt64(0), Folder: r.GetInt64(1), Row: new MembershipRow(r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.Boolean(5), r.Boolean(6))),
                ids)
            .GroupBy(r => r.Thread)
            .ToDictionary(g => g.Key, g => g.ToDictionary(r => r.Folder, r => r.Row));

        var counts = new Dictionary<long, (long Account, long Threads, long Unread)>();
        var own = new Dictionary<long, MyAddresses>();
        foreach ((long thread, long account, ThreadSummaryRow oldSummary) in threads)
        {
            ThreadMessage[] inThread = [.. messagesByThread[thread]];
            if (!own.TryGetValue(account, out MyAddresses? mine))
            {
                // 每次重算都重新讀取：同一個交易中身分可能剛被新增、刪除或改了位址
                mine = new MyAddresses(transaction.Query(OwnAddresses, r => r.GetString(0), ("@account", account)));
                own[account] = mine;
            }

            ThreadSummaryRow summary = MailRules.Summarize(inThread, mine);
            Dictionary<long, MembershipRow> after = MailRules.Memberships(inThread, Views(transaction, state, account), summary);
            Dictionary<long, MembershipRow> old = before.GetValueOrDefault(thread) ?? [];

            bool changed = false;
            if (summary != oldSummary)
            {
                transaction.Execute(
                    """
                    UPDATE thread SET subject = @subject, snippet = @snippet, senders = @senders, recipients = @recipients,
                                      message_count = @count, unread_count = @unread, starred_count = @starred, draft_count = @draft,
                                      has_attachments = @attachments
                    WHERE id = @id
                    """,
                    ("@subject", summary.Subject),
                    ("@snippet", summary.Snippet),
                    ("@senders", summary.Senders),
                    ("@recipients", summary.Recipients),
                    ("@count", summary.MessageCount),
                    ("@unread", summary.UnreadCount),
                    ("@starred", summary.StarredCount),
                    ("@draft", summary.DraftCount),
                    ("@attachments", summary.HasAttachments),
                    ("@id", thread));
                changed = true;
            }

            foreach ((long folder, MembershipRow row) in old)
            {
                if (!after.ContainsKey(folder))
                {
                    transaction.Execute("DELETE FROM thread_folder WHERE folder_id = @folder AND thread_id = @thread", ("@folder", folder), ("@thread", thread));
                    Count(counts, folder, account, -1, row.UnreadCount > 0 ? -1 : 0);
                    changed = true;
                }
            }

            foreach ((long folder, MembershipRow row) in after)
            {
                bool existed = old.TryGetValue(folder, out MembershipRow previous);
                if (existed && previous == row)
                {
                    continue;
                }

                transaction.Execute(
                    """
                    INSERT INTO thread_folder (folder_id, thread_id, message_count, unread_count, last_message_at, is_starred, has_attachments)
                    VALUES (@folder, @thread, @count, @unread, @last, @starred, @attachments)
                    ON CONFLICT (folder_id, thread_id) DO UPDATE SET
                        message_count = excluded.message_count, unread_count = excluded.unread_count, last_message_at = excluded.last_message_at,
                        is_starred = excluded.is_starred, has_attachments = excluded.has_attachments
                    """,
                    ("@folder", folder),
                    ("@thread", thread),
                    ("@count", row.MessageCount),
                    ("@unread", row.UnreadCount),
                    ("@last", row.LastMessageAt),
                    ("@starred", row.IsStarred),
                    ("@attachments", row.HasAttachments));
                Count(counts, folder, account, existed ? 0 : 1, (row.UnreadCount > 0 ? 1 : 0) - (existed && previous.UnreadCount > 0 ? 1 : 0));
                changed = true;
            }

            if (changed)
            {
                transaction.Changes.ThreadChanged(
                    new ThreadId(thread),
                    new AccountId(account),
                    old.Keys.Select(f => new FolderId(f)).ToHashSet(),
                    after.Keys.Select(f => new FolderId(f)).ToHashSet());
            }
        }

        foreach ((long folder, (long account, long threadDelta, long unreadDelta)) in counts)
        {
            if (threadDelta == 0 && unreadDelta == 0)
            {
                continue;
            }

            transaction.Execute(
                "UPDATE folder SET thread_count = thread_count + @threads, unread_thread_count = unread_thread_count + @unread WHERE id = @folder",
                ("@threads", threadDelta),
                ("@unread", unreadDelta),
                ("@folder", folder));
            transaction.Changes.FolderChanged(new FolderId(folder), new AccountId(account), FolderChangeKind.Counts);
        }
    }

    private static void Count(Dictionary<long, (long Account, long Threads, long Unread)> counts, long folder, long account, long threads, long unread)
    {
        (long _, long t, long u) = counts.GetValueOrDefault(folder);
        counts[folder] = (account, t + threads, u + unread);
    }

    /// <summary>重算一封郵件之前資料庫中的值。</summary>
    private readonly record struct StoredMessageState(
        long Id,
        long Thread,
        long Account,
        MessageFlags Flags,
        long? OrphanedAt,
        bool Superseded,
        bool IsLocalDraft);
}
