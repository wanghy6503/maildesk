using System.Globalization;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>
/// 從頭計算的對照：只讀副本、標籤指派、MIME 部分與郵件的標頭，直接依規則算出郵件旗標、討論串彙總、成員關係與計數，
/// 與資料庫中增量維護的結果比較；同時檢查各項資料不變條件。刻意不使用產品程式碼的任何規則，以免錯誤互相掩蓋。
/// </summary>
internal static class MailOracle
{
    private const long Seen = 1;
    private const long Flagged = 2;
    private const long Draft = 4;

    /// <summary>傳回所有不一致與違反不變條件之處；空的表示一致。</summary>
    public static List<string> Verify(SqliteConnection connection)
    {
        Database db = Database.Load(connection);
        var problems = new List<string>();
        var expectedFlags = new Dictionary<long, Flags>();

        // 郵件的旗標
        foreach (MessageRow m in db.Messages.Values)
        {
            Flags flags = ExpectedFlags(db, m);
            expectedFlags[m.Id] = flags;
            var stored = new Flags(m.IsVisible != 0, m.IsUnread != 0, m.IsStarred != 0, m.IsDraft != 0, m.HasAttachments != 0);
            if (stored != flags)
            {
                problems.Add($"message {m.Id}: flags {stored} expected {flags}");
            }

            // D6：孤兒若且唯若沒有副本
            bool hasPlacement = db.PlacementsByMessage[m.Id].Any();
            if (hasPlacement == (m.OrphanedAt is not null))
            {
                problems.Add($"message {m.Id}: orphaned_at {m.OrphanedAt?.ToString(CultureInfo.InvariantCulture) ?? "null"} with {db.PlacementsByMessage[m.Id].Count()} placements");
            }

            // D10：下載完整性
            PartRow[] bodies = [.. db.PartsByMessage[m.Id].Where(p => p.Role == "body")];
            long state = m.RawContentHash is not null ? 2 : bodies.Length > 0 && bodies.All(p => p.ContentHash is not null) ? 1 : 0;
            if (m.DownloadState != state)
            {
                problems.Add($"message {m.Id}: download_state {m.DownloadState} expected {state}");
            }
        }

        // 討論串的彙總與成員關係
        var expectedRows = new Dictionary<(long Folder, long Thread), Membership>();
        foreach (ThreadRow t in db.Threads.Values)
        {
            MessageRow[] members = [.. db.MessagesByThread[t.Id]
                .Where(m => db.PlacementsByMessage[m.Id].Any())
                .OrderBy(m => m.ReceivedAt).ThenBy(m => m.Id)];
            AccountRow account = db.Accounts[t.AccountId];
            string own = account.Address;
            Flags F(MessageRow m) => expectedFlags[m.Id];

            string subject = members.Length > 0 ? members[0].Subject : string.Empty;
            MessageRow? latest = members.LastOrDefault(m => !F(m).Draft) ?? members.LastOrDefault();
            var senders = new List<(string? Name, string Address)>();
            var recipients = new List<(string? Name, string Address)>();
            foreach (MessageRow m in members.Where(m => !F(m).Draft))
            {
                (List<(string?, string)> from, List<(string?, string)> to, List<(string?, string)> cc) = Addresses(m.Addresses);
                foreach ((string? name, string address) in from)
                {
                    if (!Same(address, own) && !senders.Any(s => Same(s.Address, address)))
                    {
                        senders.Add((name, address));
                    }
                }

                if (from.Any(a => Same(a.Item2, own)))
                {
                    foreach ((string? name, string address) in to.Concat(cc))
                    {
                        if (!Same(address, own) && !recipients.Any(s => Same(s.Address, address)))
                        {
                            recipients.Add((name, address));
                        }
                    }
                }
            }

            long starredCount = members.Count(m => F(m).Starred);
            bool attachments = members.Any(m => F(m).HasAttachments);
            string expected = Describe(subject, latest?.Snippet, Describe(senders), Describe(recipients), members.Length,
                members.Count(m => F(m).Unread), starredCount, members.Count(m => F(m).Draft), attachments);
            string actual = Describe(t.Subject, t.Snippet, Describe(List(t.Senders)), Describe(List(t.Recipients)), t.MessageCount,
                t.UnreadCount, t.StarredCount, t.DraftCount, t.HasAttachments != 0);
            if (expected != actual)
            {
                problems.Add($"thread {t.Id}: {actual} expected {expected}");
            }

            // 每封存在的郵件出現在哪些集合
            FolderRow starredView = db.Folders.Values.Single(f => f.AccountId == t.AccountId && f.Role == "starred");
            FolderRow allMailView = db.Folders.Values.Single(f => f.AccountId == t.AccountId && f.Role == "all_mail");
            var perCollection = new Dictionary<long, List<MessageRow>>();
            foreach (MessageRow m in members)
            {
                var collections = new HashSet<long>();
                PlacementRow[] copies = [.. db.PlacementsByMessage[m.Id]];
                foreach (PlacementRow p in copies)
                {
                    collections.Add(p.FolderId);
                }

                if (copies.Any(p => db.Folders[p.FolderId].Role == "all"))
                {
                    collections.UnionWith(db.LabelsByMessage[m.Id]);
                }

                if (F(m).Visible && F(m).Starred)
                {
                    collections.Add(starredView.Id);
                }

                if (F(m).Visible)
                {
                    collections.Add(allMailView.Id);
                }

                foreach (long collection in collections)
                {
                    if (!perCollection.TryGetValue(collection, out List<MessageRow>? list))
                    {
                        perCollection[collection] = list = [];
                    }

                    list.Add(m);
                }
            }

            foreach ((long collection, List<MessageRow> inCollection) in perCollection)
            {
                MessageRow[] sent = [.. inCollection.Where(m => !F(m).Draft)];
                long last = (sent.Length > 0 ? sent : [.. inCollection]).Max(m => m.ReceivedAt);
                expectedRows[(collection, t.Id)] = new Membership(inCollection.Count, inCollection.Count(m => F(m).Unread), last, starredCount > 0, attachments);
            }
        }

        var actualRows = db.Memberships.ToDictionary(
            r => (r.FolderId, r.ThreadId),
            r => new Membership(r.MessageCount, r.UnreadCount, r.LastMessageAt, r.IsStarred != 0, r.HasAttachments != 0));
        foreach (((long folder, long thread), Membership row) in expectedRows)
        {
            if (!actualRows.TryGetValue((folder, thread), out Membership actual))
            {
                problems.Add($"membership ({folder}, {thread}) missing; expected {row}");
            }
            else if (actual != row)
            {
                problems.Add($"membership ({folder}, {thread}): {actual} expected {row}");
            }
        }

        foreach ((long folder, long thread) in actualRows.Keys.Where(k => !expectedRows.ContainsKey(k)))
        {
            problems.Add($"membership ({folder}, {thread}) should not exist");
        }

        // 集合的計數
        foreach (FolderRow f in db.Folders.Values)
        {
            Membership[] rows = [.. expectedRows.Where(r => r.Key.Folder == f.Id).Select(r => r.Value)];
            long unread = rows.Count(r => r.Unread > 0);
            if (f.ThreadCount != rows.Length || f.UnreadThreadCount != unread)
            {
                problems.Add($"folder {f.Id}: counts ({f.ThreadCount}, {f.UnreadThreadCount}) expected ({rows.Length}, {unread})");
            }
        }

        CheckInvariants(db, problems);
        return problems;
    }

    /// <summary>D1、D4、D5、D8 與參照的帳號。</summary>
    private static void CheckInvariants(Database db, List<string> problems)
    {
        foreach (AccountRow account in db.Accounts.Values)
        {
            FolderRow[] folders = [.. db.Folders.Values.Where(f => f.AccountId == account.Id)];
            if (folders.Count(f => f.Role == "starred") != 1 || folders.Count(f => f.Role == "all_mail") != 1)
            {
                problems.Add($"account {account.Id}: must have exactly one starred and one all mail view");
            }

            if (account.UsesLabels == 0 && folders.Any(f => f.Role == "all" || f.Kind == "label"))
            {
                problems.Add($"account {account.Id}: an account without labels has an all mail folder or a label");
            }
        }

        foreach (PlacementRow p in db.Placements)
        {
            MessageRow m = db.Messages[p.MessageId];
            FolderRow f = db.Folders[p.FolderId];
            if (f.AccountId != m.AccountId || f.Kind != "folder")
            {
                problems.Add($"placement {p.Id}: folder {f.Id} is not a folder of message {m.Id}'s account");
            }
        }

        foreach (MessageRow m in db.Messages.Values)
        {
            if (db.Threads[m.ThreadId].AccountId != m.AccountId)
            {
                problems.Add($"message {m.Id}: thread {m.ThreadId} belongs to another account");
            }

            foreach (long label in db.LabelsByMessage[m.Id])
            {
                FolderRow f = db.Folders[label];
                if (f.AccountId != m.AccountId || f.Kind != "label")
                {
                    problems.Add($"message {m.Id}: label {label} is not a label of its account");
                }
            }

            // D4：使用標籤的帳號每封郵件最多一份副本，只在所有郵件、垃圾郵件或垃圾桶
            if (db.Accounts[m.AccountId].UsesLabels != 0)
            {
                PlacementRow[] copies = [.. db.PlacementsByMessage[m.Id]];
                if (copies.Length > 1 || copies.Any(p => db.Folders[p.FolderId].Role is not ("all" or "junk" or "trash")))
                {
                    problems.Add($"message {m.Id}: breaks the single placement rule of accounts that use labels");
                }
            }
        }

        foreach (MembershipRow r in db.Memberships)
        {
            if (db.Folders[r.FolderId].AccountId != db.Threads[r.ThreadId].AccountId)
            {
                problems.Add($"membership ({r.FolderId}, {r.ThreadId}) crosses accounts");
            }
        }

        foreach (ReferenceRow r in db.References)
        {
            if (db.Threads[r.ThreadId].AccountId != r.AccountId)
            {
                problems.Add($"reference {r.HeaderMessageId} of account {r.AccountId} points to a thread of another account");
            }
        }

        // D8：沒有任何郵件的討論串不存在
        foreach (ThreadRow t in db.Threads.Values)
        {
            if (!db.MessagesByThread[t.Id].Any())
            {
                problems.Add($"thread {t.Id} has no message");
            }
        }
    }

    private static Flags ExpectedFlags(Database db, MessageRow m)
    {
        (long Flags, string Role)[] copies = [.. db.PlacementsByMessage[m.Id].Select(p => (p.Flags, db.Folders[p.FolderId].Role))];
        if (copies.Length == 0)
        {
            return default;
        }

        bool visible = copies.Any(c => c.Role is not ("trash" or "junk"));
        bool draftLabel = db.LabelsByMessage[m.Id].Any(l => db.Folders[l].Role == "drafts");
        bool draft = visible && (copies.Any(c => (c.Flags & Draft) != 0 || c.Role == "drafts") || draftLabel);
        bool unread = !draft && copies.Any(c => (c.Flags & Seen) == 0);
        bool starred = copies.Any(c => (c.Flags & Flagged) != 0);
        bool attachments = db.PartsByMessage[m.Id].Any(p => p.Role == "attachment");
        return new Flags(visible, unread, starred, draft, attachments);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static (List<(string?, string)> From, List<(string?, string)> To, List<(string?, string)> Cc) Addresses(string json)
    {
        using var document = JsonDocument.Parse(json);
        return (Read(document.RootElement, "from"), Read(document.RootElement, "to"), Read(document.RootElement, "cc"));

        static List<(string?, string)> Read(JsonElement root, string name) =>
            root.TryGetProperty(name, out JsonElement array) ? ListOf(array) : [];
    }

    private static List<(string?, string)> List(string json)
    {
        using var document = JsonDocument.Parse(json);
        return ListOf(document.RootElement);
    }

    private static List<(string?, string)> ListOf(JsonElement array) =>
        [.. array.EnumerateArray().Select(e => (e.GetProperty("name").GetString(), e.GetProperty("address").GetString()!))];

    private static string Describe(List<(string? Name, string Address)> addresses) =>
        string.Join(";", addresses.Select(a => $"{a.Name ?? "<null>"}<{a.Address}>"));

    private static string Describe(string subject, string? snippet, string senders, string recipients, long count, long unread, long starred, long drafts, bool attachments) =>
        $"subject='{subject}' snippet='{snippet ?? "<null>"}' senders=[{senders}] recipients=[{recipients}] count={count} unread={unread} starred={starred} drafts={drafts} attachments={attachments}";

    private readonly record struct Flags(bool Visible, bool Unread, bool Starred, bool Draft, bool HasAttachments);

    private readonly record struct Membership(long Count, long Unread, long Last, bool Starred, bool Attachments);

    /// <summary>整個郵件資料庫的內容，讀進記憶體後以 LINQ 計算。</summary>
    internal sealed class Database
    {
        public required Dictionary<long, AccountRow> Accounts { get; init; }

        public required Dictionary<long, FolderRow> Folders { get; init; }

        public required Dictionary<long, ThreadRow> Threads { get; init; }

        public required Dictionary<long, MessageRow> Messages { get; init; }

        public required List<PlacementRow> Placements { get; init; }

        public required List<LabelRow> Labels { get; init; }

        public required List<PartRow> Parts { get; init; }

        public required List<MembershipRow> Memberships { get; init; }

        public required List<ReferenceRow> References { get; init; }

        public required ILookup<long, PlacementRow> PlacementsByMessage { get; init; }

        public required ILookup<long, long> LabelsByMessage { get; init; }

        public required ILookup<long, PartRow> PartsByMessage { get; init; }

        public required ILookup<long, MessageRow> MessagesByThread { get; init; }

        public static Database Load(SqliteConnection connection)
        {
            List<MessageRow> messages = connection.Query<MessageRow>(
                """
                SELECT id AS Id, account_id AS AccountId, thread_id AS ThreadId, subject AS Subject, snippet AS Snippet, addresses AS Addresses,
                       received_at AS ReceivedAt, raw_content_hash AS RawContentHash, download_state AS DownloadState, is_visible AS IsVisible,
                       is_unread AS IsUnread, is_starred AS IsStarred, is_draft AS IsDraft, has_attachments AS HasAttachments, orphaned_at AS OrphanedAt
                FROM message
                """).AsList();
            List<PlacementRow> placements = connection.Query<PlacementRow>(
                "SELECT id AS Id, message_id AS MessageId, folder_id AS FolderId, uid_validity AS UidValidity, uid AS Uid, flags AS Flags FROM placement").AsList();
            List<LabelRow> labels = connection.Query<LabelRow>("SELECT message_id AS MessageId, label_id AS LabelId FROM message_label").AsList();
            List<PartRow> parts = connection.Query<PartRow>(
                "SELECT message_id AS MessageId, section AS Section, role AS Role, content_hash AS ContentHash, fetched_at AS FetchedAt FROM message_part").AsList();
            return new Database
            {
                Accounts = connection.Query<AccountRow>("SELECT id AS Id, address AS Address, uses_labels AS UsesLabels FROM account").ToDictionary(a => a.Id),
                Folders = connection.Query<FolderRow>(
                    """
                    SELECT id AS Id, account_id AS AccountId, kind AS Kind, path AS Path, delimiter AS Delimiter, role AS Role,
                           thread_count AS ThreadCount, unread_thread_count AS UnreadThreadCount
                    FROM folder
                    """).ToDictionary(f => f.Id),
                Threads = connection.Query<ThreadRow>(
                    """
                    SELECT id AS Id, account_id AS AccountId, subject AS Subject, snippet AS Snippet, senders AS Senders, recipients AS Recipients,
                           message_count AS MessageCount, unread_count AS UnreadCount, starred_count AS StarredCount, draft_count AS DraftCount,
                           has_attachments AS HasAttachments
                    FROM thread
                    """).ToDictionary(t => t.Id),
                Messages = messages.ToDictionary(m => m.Id),
                Placements = placements,
                Labels = labels,
                Parts = parts,
                Memberships = connection.Query<MembershipRow>(
                    """
                    SELECT folder_id AS FolderId, thread_id AS ThreadId, message_count AS MessageCount, unread_count AS UnreadCount,
                           last_message_at AS LastMessageAt, is_starred AS IsStarred, has_attachments AS HasAttachments
                    FROM thread_folder
                    """).AsList(),
                References = connection.Query<ReferenceRow>(
                    "SELECT account_id AS AccountId, header_message_id AS HeaderMessageId, thread_id AS ThreadId FROM thread_reference").AsList(),
                PlacementsByMessage = placements.ToLookup(p => p.MessageId),
                LabelsByMessage = labels.ToLookup(l => l.MessageId, l => l.LabelId),
                PartsByMessage = parts.ToLookup(p => p.MessageId),
                MessagesByThread = messages.ToLookup(m => m.ThreadId),
            };
        }
    }

    /// <summary>
    /// 一個時間點的資料庫摘要，比較交易前後以檢查變更集：哪些帳號、集合、討論串與郵件改變了，以及討論串前後所屬的集合。
    /// </summary>
    internal sealed class Snapshot
    {
        public required Dictionary<long, string> Accounts { get; init; }

        /// <summary>集合 → (帳號, 結構, 計數)。</summary>
        public required Dictionary<long, (long Account, string Structure, string Counts)> Folders { get; init; }

        /// <summary>討論串 → (帳號, 彙總與成員關係列, 所屬的集合)。</summary>
        public required Dictionary<long, (long Account, string State, HashSet<long> Collections)> Threads { get; init; }

        /// <summary>郵件 → (帳號, 討論串, 旗標、副本、標籤與內容)。</summary>
        public required Dictionary<long, (long Account, long Thread, string State)> Messages { get; init; }

        public static Snapshot Take(SqliteConnection connection)
        {
            Database db = Database.Load(connection);
            ILookup<long, MembershipRow> memberships = db.Memberships.ToLookup(r => r.ThreadId);
            return new Snapshot
            {
                Accounts = connection.Query<(long, string, long)>("SELECT id, address, uses_labels FROM account")
                    .ToDictionary(a => a.Item1, a => $"{a.Item2}|{a.Item3}"),
                Folders = db.Folders.Values.ToDictionary(
                    f => f.Id,
                    f => (f.AccountId, $"{f.Kind}|{f.Path}|{f.Delimiter}|{f.Role}", $"{f.ThreadCount}|{f.UnreadThreadCount}")),
                Threads = db.Threads.Values.ToDictionary(
                    t => t.Id,
                    t =>
                    {
                        MembershipRow[] rows = [.. memberships[t.Id].OrderBy(r => r.FolderId)];
                        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"{t.Subject}|{t.Snippet}|{t.Senders}|{t.Recipients}|{t.MessageCount}|{t.UnreadCount}|{t.StarredCount}|{t.DraftCount}|{t.HasAttachments}"));
                        foreach (MembershipRow r in rows)
                        {
                            text.Append(CultureInfo.InvariantCulture, $";{r.FolderId}:{r.MessageCount}:{r.UnreadCount}:{r.LastMessageAt}:{r.IsStarred}:{r.HasAttachments}");
                        }

                        return (t.AccountId, text.ToString(), rows.Select(r => r.FolderId).ToHashSet());
                    }),
                Messages = db.Messages.Values.ToDictionary(
                    m => m.Id,
                    m =>
                    {
                        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"{m.IsVisible}{m.IsUnread}{m.IsStarred}{m.IsDraft}{m.HasAttachments}|{m.RawContentHash}|{m.DownloadState}|{m.Snippet}"));
                        foreach (PlacementRow p in db.PlacementsByMessage[m.Id].OrderBy(p => p.Id))
                        {
                            text.Append(CultureInfo.InvariantCulture, $";p{p.FolderId}:{p.UidValidity}:{p.Uid}:{p.Flags}");
                        }

                        foreach (long label in db.LabelsByMessage[m.Id].Order())
                        {
                            text.Append(CultureInfo.InvariantCulture, $";l{label}");
                        }

                        foreach (PartRow part in db.PartsByMessage[m.Id].OrderBy(p => p.Section, StringComparer.Ordinal))
                        {
                            text.Append(CultureInfo.InvariantCulture, $";s{part.Section}:{part.ContentHash}");
                        }

                        return (m.AccountId, m.ThreadId, text.ToString());
                    }),
            };
        }
    }

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    internal sealed class AccountRow
    {
        public long Id { get; set; }

        public string Address { get; set; } = string.Empty;

        public long UsesLabels { get; set; }
    }

    internal sealed class FolderRow
    {
        public long Id { get; set; }

        public long AccountId { get; set; }

        public string Kind { get; set; } = string.Empty;

        public string Path { get; set; } = string.Empty;

        public string? Delimiter { get; set; }

        public string Role { get; set; } = string.Empty;

        public long ThreadCount { get; set; }

        public long UnreadThreadCount { get; set; }
    }

    internal sealed class ThreadRow
    {
        public long Id { get; set; }

        public long AccountId { get; set; }

        public string Subject { get; set; } = string.Empty;

        public string? Snippet { get; set; }

        public string Senders { get; set; } = string.Empty;

        public string Recipients { get; set; } = string.Empty;

        public long MessageCount { get; set; }

        public long UnreadCount { get; set; }

        public long StarredCount { get; set; }

        public long DraftCount { get; set; }

        public long HasAttachments { get; set; }
    }

    internal sealed class MessageRow
    {
        public long Id { get; set; }

        public long AccountId { get; set; }

        public long ThreadId { get; set; }

        public string Subject { get; set; } = string.Empty;

        public string? Snippet { get; set; }

        public string Addresses { get; set; } = string.Empty;

        public long ReceivedAt { get; set; }

        public string? RawContentHash { get; set; }

        public long DownloadState { get; set; }

        public long IsVisible { get; set; }

        public long IsUnread { get; set; }

        public long IsStarred { get; set; }

        public long IsDraft { get; set; }

        public long HasAttachments { get; set; }

        public long? OrphanedAt { get; set; }
    }

    internal sealed class PlacementRow
    {
        public long Id { get; set; }

        public long MessageId { get; set; }

        public long FolderId { get; set; }

        public long UidValidity { get; set; }

        public long Uid { get; set; }

        public long Flags { get; set; }
    }

    internal sealed class LabelRow
    {
        public long MessageId { get; set; }

        public long LabelId { get; set; }
    }

    internal sealed class PartRow
    {
        public long MessageId { get; set; }

        public string Section { get; set; } = string.Empty;

        public string Role { get; set; } = string.Empty;

        public string? ContentHash { get; set; }

        public long? FetchedAt { get; set; }
    }

    internal sealed class MembershipRow
    {
        public long FolderId { get; set; }

        public long ThreadId { get; set; }

        public long MessageCount { get; set; }

        public long UnreadCount { get; set; }

        public long LastMessageAt { get; set; }

        public long IsStarred { get; set; }

        public long HasAttachments { get; set; }
    }

    internal sealed class ReferenceRow
    {
        public long AccountId { get; set; }

        public string HeaderMessageId { get; set; } = string.Empty;

        public long ThreadId { get; set; }
    }
#pragma warning restore CA1812
}
