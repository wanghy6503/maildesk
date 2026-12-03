using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Mail;

public sealed partial class MailStore
{
    /// <summary>
    /// 先重算被動到的郵件的旗標與孤兒時間，再整列重算被動到的討論串與它的成員關係列，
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

        List<(long Id, long Thread, long Account, MessageFlags Flags, long? OrphanedAt)> stored = transaction.Query(
            """
            SELECT id, thread_id, account_id, is_visible, is_unread, is_starred, is_draft, has_attachments, orphaned_at
            FROM message WHERE id IN (SELECT value FROM json_each(@ids))
            """,
            r => (
                r.GetInt64(0),
                r.GetInt64(1),
                r.GetInt64(2),
                new MessageFlags(r.Boolean(3), r.Boolean(4), r.Boolean(5), r.Boolean(6), r.Boolean(7)),
                r.Int64OrNull(8)),
            ids);
        if (stored.Count == 0)
        {
            return;
        }

        ILookup<long, PlacementFacts> placements = transaction.Query(
                "SELECT p.message_id, p.folder_id, f.role, p.flags FROM placement p JOIN folder f ON f.id = p.folder_id WHERE p.message_id IN (SELECT value FROM json_each(@ids))",
                r => (Message: r.GetInt64(0), Placement: new PlacementFacts(r.GetInt64(1), r.GetString(2), r.GetInt64(3))),
                ids)
            .ToLookup(p => p.Message, p => p.Placement);
        HashSet<long> draftLabels = [.. transaction.Query(
            "SELECT ml.message_id FROM message_label ml JOIN folder f ON f.id = ml.label_id WHERE f.role = 'drafts' AND ml.message_id IN (SELECT value FROM json_each(@ids))",
            r => r.GetInt64(0),
            ids)];
        HashSet<long> attachments = [.. transaction.Query(
            "SELECT message_id FROM message_part WHERE role = 'attachment' AND message_id IN (SELECT value FROM json_each(@ids))",
            r => r.GetInt64(0),
            ids)];

        foreach ((long id, long thread, long account, MessageFlags flags, long? orphanedAt) in stored)
        {
            PlacementFacts[] copies = [.. placements[id]];
            MessageFlags computed = MailRules.ComputeFlags(copies, draftLabels.Contains(id), attachments.Contains(id));

            // 失去最後一份副本時記錄成為孤兒的時間，再次出現副本時清除
            long? orphaned = copies.Length > 0 ? null : orphanedAt ?? Now(state);
            if (computed == flags && orphaned == orphanedAt)
            {
                continue;
            }

            transaction.Execute(
                """
                UPDATE message SET is_visible = @visible, is_unread = @unread, is_starred = @starred, is_draft = @draft,
                                   has_attachments = @attachments, orphaned_at = @orphanedAt
                WHERE id = @id
                """,
                ("@visible", computed.Visible),
                ("@unread", computed.Unread),
                ("@starred", computed.Starred),
                ("@draft", computed.Draft),
                ("@attachments", computed.HasAttachments),
                ("@orphanedAt", orphaned),
                ("@id", id));
            state.Threads.Add(thread);
            if (computed != flags)
            {
                transaction.Changes.MessageChanged(new MessageId(id), new ThreadId(thread), new AccountId(account));
            }
        }
    }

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

        // 只有存在的郵件（有副本、沒有孤兒時間）計入討論串
        List<(long Thread, ThreadMessage Message)> members = transaction.Query(
            """
            SELECT id, thread_id, received_at, subject, snippet, addresses, is_visible, is_unread, is_starred, is_draft, has_attachments
            FROM message WHERE thread_id IN (SELECT value FROM json_each(@ids)) AND orphaned_at IS NULL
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
        foreach ((long message, PlacementFacts placement) in transaction.Query(
            """
            SELECT p.message_id, p.folder_id, f.role, p.flags
            FROM message m JOIN placement p ON p.message_id = m.id JOIN folder f ON f.id = p.folder_id
            WHERE m.thread_id IN (SELECT value FROM json_each(@ids)) AND m.orphaned_at IS NULL
            """,
            r => (r.GetInt64(0), new PlacementFacts(r.GetInt64(1), r.GetString(2), r.GetInt64(3))),
            ids))
        {
            messages[message].Placements.Add(placement);
        }

        foreach ((long message, long label) in transaction.Query(
            """
            SELECT ml.message_id, ml.label_id
            FROM message m JOIN message_label ml ON ml.message_id = m.id
            WHERE m.thread_id IN (SELECT value FROM json_each(@ids)) AND m.orphaned_at IS NULL
            """,
            r => (r.GetInt64(0), r.GetInt64(1)),
            ids))
        {
            messages[message].Labels.Add(label);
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
        foreach ((long thread, long account, ThreadSummaryRow oldSummary) in threads)
        {
            ThreadMessage[] inThread = [.. messagesByThread[thread]];
            ThreadSummaryRow summary = MailRules.Summarize(inThread, Account(transaction, state, account).Address);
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
}
