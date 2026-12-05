using System.Globalization;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>
/// 從頭計算的對照：只讀副本、標籤指派、操作日誌、草稿、MIME 部分與郵件的標頭，直接依規則算出有效副本與有效標籤，
/// 再算出郵件旗標、是否被取代、討論串彙總、成員關係與計數，與資料庫中增量維護的結果比較；同時檢查各項資料不變條件。
/// 刻意不使用產品程式碼的任何規則，以免錯誤互相掩蓋。
/// </summary>
internal static class MailOracle
{
    private const long Seen = 1;
    private const long Flagged = 2;
    private const long Draft = 4;

    private static readonly string[] Unfinished = ["pending", "sending", "awaiting_destination"];

    /// <summary>草稿的這三種狀態（也就是每一種狀態）都使伺服器上 Message-ID 相同的草稿郵件被取代。</summary>
    private static readonly string[] Superseding = ["editing", "discarded", "submitted"];

    /// <summary>傳回所有不一致與違反不變條件之處；空的表示一致。</summary>
    public static List<string> Verify(SqliteConnection connection)
    {
        Database db = Database.Load(connection);
        var problems = new List<string>();
        var expectedFlags = new Dictionary<long, Flags>();
        var superseded = new HashSet<long>();
        Dictionary<long, Projection> effective = Project(db);

        // 郵件的旗標
        foreach (MessageRow m in db.Messages.Values)
        {
            Flags flags = ExpectedFlags(db, effective[m.Id], m);
            expectedFlags[m.Id] = flags;
            var stored = new Flags(m.IsVisible != 0, m.IsUnread != 0, m.IsStarred != 0, m.IsDraft != 0, m.HasAttachments != 0);
            if (stored != flags)
            {
                problems.Add($"message {m.Id}: flags {stored} expected {flags}");
            }

            // 被取代的伺服器副本：是草稿、不是本機草稿郵件、同一帳號有編輯中、已捨棄或已提交的草稿與它 Message-ID 相同
            bool replaced = flags.Draft
                && !m.IdentityKey.StartsWith("d:", StringComparison.Ordinal)
                && m.HeaderMessageId is not null
                && db.Drafts.Any(d => d.AccountId == m.AccountId && d.HeaderMessageId == m.HeaderMessageId && Superseding.Contains(d.State, StringComparer.Ordinal));
            if (replaced)
            {
                superseded.Add(m.Id);
            }

            if ((m.IsSuperseded != 0) != replaced)
            {
                problems.Add($"message {m.Id}: is_superseded {m.IsSuperseded} expected {replaced}");
            }

            // D6：孤兒若且唯若沒有有效副本
            bool exists = effective[m.Id].Copies.Count > 0;
            if (exists == (m.OrphanedAt is not null))
            {
                problems.Add($"message {m.Id}: orphaned_at {m.OrphanedAt?.ToString(CultureInfo.InvariantCulture) ?? "null"} with {effective[m.Id].Copies.Count} effective copies");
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
                .Where(m => effective[m.Id].Copies.Count > 0 && !superseded.Contains(m.Id))
                .OrderBy(m => m.ReceivedAt).ThenBy(m => m.Id)];
            // 帳號本身的位址：帳號與它所有寄件身分的位址，以等價形式（不分大小寫、去掉本機部分的 + 標記）比較
            AccountRow account = db.Accounts[t.AccountId];
            HashSet<string> own = [Equivalent(account.Address), .. db.IdentityAddresses[t.AccountId].Select(Equivalent)];
            bool Mine(string address) => own.Contains(Equivalent(address));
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
                    if (!Mine(address) && !senders.Any(s => Same(s.Address, address)))
                    {
                        senders.Add((name, address));
                    }
                }

                if (from.Any(a => Mine(a.Item2)))
                {
                    foreach ((string? name, string address) in to.Concat(cc))
                    {
                        if (!Mine(address) && !recipients.Any(s => Same(s.Address, address)))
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
                Projection projection = effective[m.Id];
                foreach (Copy p in projection.Copies)
                {
                    collections.Add(p.Folder);
                }

                if (projection.Copies.Any(p => p.Role == "all"))
                {
                    collections.UnionWith(projection.Labels);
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
        CheckOperations(db, effective, problems);
        CheckDrafts(db, problems);
        return problems;
    }

    /// <summary>
    /// 編輯中的草稿恰好有一封本機草稿郵件（識別鍵 d: 加草稿識別碼、同一帳號、草稿記錄它的討論串），
    /// 已捨棄與已提交的草稿沒有；每封本機草稿郵件都屬於一份編輯中的草稿；草稿的身分屬於草稿的帳號。
    /// </summary>
    private static void CheckDrafts(Database db, List<string> problems)
    {
        foreach (DraftRow d in db.Drafts)
        {
            if (d.State == "editing")
            {
                if (d.MessageId is not { } message || !db.Messages.TryGetValue(message, out MessageRow? local))
                {
                    problems.Add($"draft {d.Id}: editing without a local draft message");
                    continue;
                }

                if (local.IdentityKey != $"d:{d.Id}" || local.AccountId != d.AccountId || local.ThreadId != d.ThreadId)
                {
                    problems.Add($"draft {d.Id}: local draft message {message} has key {local.IdentityKey}, account {local.AccountId}, thread {local.ThreadId}");
                }

                if (local.HeaderMessageId != d.HeaderMessageId)
                {
                    problems.Add($"draft {d.Id}: local draft message {message} has Message-ID {local.HeaderMessageId}, the draft {d.HeaderMessageId}");
                }
            }
            else if (d.MessageId is not null)
            {
                problems.Add($"draft {d.Id}: {d.State} but still has local draft message {d.MessageId}");
            }

            if (d.IdentityId is { } identity && db.Identities[identity] != d.AccountId)
            {
                problems.Add($"draft {d.Id}: identity {identity} belongs to another account");
            }
        }

        foreach (MessageRow m in db.Messages.Values.Where(m => m.IdentityKey.StartsWith("d:", StringComparison.Ordinal)))
        {
            if (!db.Drafts.Any(d => d.State == "editing" && d.MessageId == m.Id && $"d:{d.Id}" == m.IdentityKey))
            {
                problems.Add($"message {m.Id}: local draft message {m.IdentityKey} without an editing draft");
            }
        }
    }

    /// <summary>
    /// 有效副本與有效標籤：從已確認的副本與標籤指派開始，依操作的識別碼順序套用以這封郵件為目標的
    /// 每一個等待中、送出中與等待目的地的操作。目標副本已不在有效副本中時那個目標沒有效果。
    /// </summary>
    private static Dictionary<long, Projection> Project(Database db)
    {
        var projected = db.Messages.Values.ToDictionary(
            m => m.Id,
            m => new Projection(
                [.. db.PlacementsByMessage[m.Id].Select(p => new Copy(p.FolderId, db.Folders[p.FolderId].Role, p.Flags, p.UidValidity, p.Uid, 0))],
                [.. db.LabelsByMessage[m.Id]]));

        foreach (TargetRow target in db.Targets.OrderBy(t => t.OperationId).ThenBy(t => t.Id))
        {
            OperationRow operation = db.Operations[target.OperationId];
            if (!Unfinished.Contains(operation.State, StringComparer.Ordinal) || !projected.TryGetValue(target.MessageId, out Projection? state))
            {
                continue;
            }

            Copy[] matched = [.. state.Copies.Where(c => Matches(c, operation, target))];
            switch (operation.Kind)
            {
                case "set_flag":
                    long bit = operation.Flag == "seen" ? Seen : Flagged;
                    foreach (Copy copy in matched)
                    {
                        state.Copies[state.Copies.IndexOf(copy)] = copy with { Flags = operation.Value == 1 ? copy.Flags | bit : copy.Flags & ~bit };
                    }

                    break;
                case "set_label" when matched.Length > 0 && operation.LabelId is { } label:
                    if (operation.Value == 1)
                    {
                        state.Labels.Add(label);
                    }
                    else
                    {
                        state.Labels.Remove(label);
                    }

                    break;
                case "move":
                    long destination = operation.DestinationId!.Value;
                    foreach (Copy copy in matched)
                    {
                        state.Copies.Remove(copy);
                        state.Copies.Add(new Copy(destination, db.Folders[destination].Role, copy.Flags, 0, 0, operation.Id));
                    }

                    break;
                case "expunge" or "empty_folder":
                    foreach (Copy copy in matched)
                    {
                        state.Copies.Remove(copy);
                    }

                    break;
                default:
                    break;
            }
        }

        // 編輯中草稿的本機草稿郵件有一份本機副本（已讀與草稿）：在帳號草稿角色的資料夾或標籤，沒有時在所有郵件檢視集合
        foreach (DraftRow draft in db.Drafts.Where(d => d.State == "editing" && d.MessageId is not null))
        {
            if (!projected.TryGetValue(draft.MessageId!.Value, out Projection? state))
            {
                continue;
            }

            FolderRow place = db.Folders.Values.FirstOrDefault(f => f.AccountId == draft.AccountId && f.Role == "drafts")
                ?? db.Folders.Values.Single(f => f.AccountId == draft.AccountId && f.Role == "all_mail");
            state.Copies.Add(new Copy(place.Id, place.Role, Seen | Draft, 0, 0, 0) { Local = true });
        }

        return projected;
    }

    private static bool Matches(Copy copy, OperationRow operation, TargetRow target) =>
        operation.UidValidity is { } epoch && target.Uid is { } uid
            ? copy.PendingFrom == 0 && copy.Folder == operation.FolderId && copy.Epoch == epoch && copy.Uid == uid
            : operation.DependsOn is { } producer && copy.PendingFrom == producer;

    /// <summary>D18、D20、D21、D22 與批次的參照。</summary>
    private static void CheckOperations(Database db, Dictionary<long, Projection> effective, List<string> problems)
    {
        ILookup<long, TargetRow> byOperation = db.Targets.ToLookup(t => t.OperationId);
        foreach (OperationRow o in db.Operations.Values)
        {
            // D18：操作的目標、相依的操作、資料夾、目的地與標籤都和操作屬於同一個帳號
            foreach (long collection in new[] { o.FolderId, o.DestinationId, o.LabelId }.Where(c => c is not null).Select(c => c!.Value))
            {
                if (db.Folders[collection].AccountId != o.AccountId)
                {
                    problems.Add($"operation {o.Id}: collection {collection} belongs to another account");
                }
            }

            if (o.DependsOn is { } producer && db.Operations[producer].AccountId != o.AccountId)
            {
                problems.Add($"operation {o.Id}: depends on an operation of another account");
            }

            TargetRow[] targets = [.. byOperation[o.Id]];
            foreach (TargetRow target in targets.Where(t => db.Messages[t.MessageId].AccountId != o.AccountId))
            {
                problems.Add($"operation {o.Id}: target message {target.MessageId} belongs to another account");
            }

            if (!Unfinished.Contains(o.State, StringComparer.Ordinal))
            {
                continue;
            }

            // D21：有未結束操作的郵件不被清除，所以未結束的操作一定還有目標
            if (targets.Length == 0)
            {
                problems.Add($"operation {o.Id}: unfinished with no target");
            }

            // D20：目標是待定副本的操作相依於產生它的操作；繫結之前沒有世代與 UID，繫結之後都有
            if (o.UidValidity is null)
            {
                if (o.DependsOn is null)
                {
                    problems.Add($"operation {o.Id}: unfinished without an epoch and without a move to depend on");
                }

                if (targets.Any(t => t.Uid is not null))
                {
                    problems.Add($"operation {o.Id}: a target has a uid before the move it depends on is bound");
                }
            }
            else if (targets.Any(t => t.Uid is null))
            {
                problems.Add($"operation {o.Id}: a target has no uid although the operation has an epoch");
            }

            // D22：送出中的搬移有核對需要的資料
            if (o is { Kind: "move", State: "sending", DestinationUidNext: null })
            {
                problems.Add($"operation {o.Id}: a move that is being sent has no destination UIDNEXT");
            }

            // 未結束的操作一定還有它的資料夾
            if (o.FolderId is null)
            {
                problems.Add($"operation {o.Id}: unfinished without a folder");
            }
        }

        // 使用標籤的帳號每封郵件最多一份有效副本；本機副本不在伺服器上，不受這條規則限制
        foreach ((long message, Projection projection) in effective)
        {
            Copy[] remote = [.. projection.Copies.Where(c => !c.Local)];
            if (db.Accounts[db.Messages[message].AccountId].UsesLabels != 0
                && (remote.Length > 1 || remote.Any(c => c.Role is not ("all" or "junk" or "trash"))))
            {
                problems.Add($"message {message}: breaks the single effective copy rule of accounts that use labels");
            }
        }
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

    private static Flags ExpectedFlags(Database db, Projection projection, MessageRow m)
    {
        List<Copy> copies = projection.Copies;
        if (copies.Count == 0)
        {
            return default;
        }

        bool visible = copies.Any(c => c.Role is not ("trash" or "junk"));
        bool draftLabel = projection.Labels.Any(l => db.Folders[l].Role == "drafts");
        bool draft = visible && (copies.Any(c => (c.Flags & Draft) != 0 || c.Role == "drafts") || draftLabel);
        bool unread = !draft && copies.Any(c => (c.Flags & Seen) == 0);
        bool starred = copies.Any(c => (c.Flags & Flagged) != 0);
        bool attachments = db.PartsByMessage[m.Id].Any(p => p.Role == "attachment");
        return new Flags(visible, unread, starred, draft, attachments);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>位址的等價形式：小寫，並去掉本機部分中第一個 + 到 @ 之間的文字。</summary>
    private static string Equivalent(string address)
    {
        string lowered = address.Trim().ToLowerInvariant();
        int at = lowered.LastIndexOf('@');
        int plus = at > 0 ? lowered.IndexOf('+', 0, at) : -1;
        return plus < 0 ? lowered : lowered[..plus] + lowered[at..];
    }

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

    /// <summary>一份有效副本；待定副本的世代與 UID 是 0，改以產生它的搬移指認。本機副本另外標記。</summary>
    private readonly record struct Copy(long Folder, string Role, long Flags, long Epoch, long Uid, long PendingFrom)
    {
        public bool Local { get; init; }
    }

    /// <summary>一封郵件投影後的有效副本與有效標籤。</summary>
    private sealed record Projection(List<Copy> Copies, HashSet<long> Labels);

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

        public required Dictionary<long, OperationRow> Operations { get; init; }

        public required List<TargetRow> Targets { get; init; }

        public required List<DraftRow> Drafts { get; init; }

        /// <summary>身分 → 帳號。</summary>
        public required Dictionary<long, long> Identities { get; init; }

        /// <summary>帳號 → 它所有寄件身分的位址。</summary>
        public required ILookup<long, string> IdentityAddresses { get; init; }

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
                       is_unread AS IsUnread, is_starred AS IsStarred, is_draft AS IsDraft, has_attachments AS HasAttachments, orphaned_at AS OrphanedAt,
                       identity_key AS IdentityKey, header_message_id AS HeaderMessageId, is_superseded AS IsSuperseded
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
                Operations = connection.Query<OperationRow>(
                    """
                    SELECT id AS Id, account_id AS AccountId, batch_id AS BatchId, kind AS Kind, state AS State, folder_id AS FolderId,
                           uid_validity AS UidValidity, flag AS Flag, value AS Value, label_id AS LabelId, destination_id AS DestinationId,
                           depends_on AS DependsOn, destination_uid_next AS DestinationUidNext
                    FROM operation
                    """).ToDictionary(o => o.Id),
                Targets = connection.Query<TargetRow>(
                    "SELECT id AS Id, operation_id AS OperationId, message_id AS MessageId, uid AS Uid FROM operation_target").AsList(),
                Drafts = connection.Query<DraftRow>(
                    """
                    SELECT id AS Id, account_id AS AccountId, identity_id AS IdentityId, state AS State, header_message_id AS HeaderMessageId,
                           message_id AS MessageId, thread_id AS ThreadId
                    FROM draft
                    """).AsList(),
                Identities = connection.Query<(long, long)>("SELECT id, account_id FROM identity").ToDictionary(i => i.Item1, i => i.Item2),
                IdentityAddresses = connection.Query<(long, string)>("SELECT account_id, address FROM identity").ToLookup(i => i.Item1, i => i.Item2),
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

            // 郵件的狀態只記操作「有沒有套入投影」與「要不要使用者處理」，不記確切的狀態：
            // 等待中改為送出中、記錄一次失敗的嘗試都不改變投影，刪除保留期限已過的操作也不改變投影
            ILookup<long, string> operations = db.Targets
                .Where(t => db.Operations[t.OperationId].State is not ("done" or "cancelled"))
                .ToLookup(
                    t => t.MessageId,
                    t => string.Create(
                        CultureInfo.InvariantCulture,
                        $"o{t.OperationId}:{(db.Operations[t.OperationId].State == "failed" ? "attention" : "projected")}:{t.Uid}"));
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
                        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"{m.IsVisible}{m.IsUnread}{m.IsStarred}{m.IsDraft}{m.HasAttachments}{m.IsSuperseded}|{m.RawContentHash}|{m.DownloadState}|{m.Snippet}"));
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

                        foreach (string operation in operations[m.Id].Order(StringComparer.Ordinal))
                        {
                            text.Append(CultureInfo.InvariantCulture, $";{operation}");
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

        public string IdentityKey { get; set; } = string.Empty;

        public string? HeaderMessageId { get; set; }

        public long IsSuperseded { get; set; }
    }

    internal sealed class DraftRow
    {
        public long Id { get; set; }

        public long AccountId { get; set; }

        public long? IdentityId { get; set; }

        public string State { get; set; } = string.Empty;

        public string HeaderMessageId { get; set; } = string.Empty;

        public long? MessageId { get; set; }

        public long? ThreadId { get; set; }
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

    internal sealed class OperationRow
    {
        public long Id { get; set; }

        public long AccountId { get; set; }

        public long BatchId { get; set; }

        public string Kind { get; set; } = string.Empty;

        public string State { get; set; } = string.Empty;

        public long? FolderId { get; set; }

        public long? UidValidity { get; set; }

        public string? Flag { get; set; }

        public long? Value { get; set; }

        public long? LabelId { get; set; }

        public long? DestinationId { get; set; }

        public long? DependsOn { get; set; }

        public long? DestinationUidNext { get; set; }
    }

    internal sealed class TargetRow
    {
        public long Id { get; set; }

        public long OperationId { get; set; }

        public long MessageId { get; set; }

        public long? Uid { get; set; }
    }
#pragma warning restore CA1812
}
