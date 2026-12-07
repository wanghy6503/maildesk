using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Mail;

/// <summary>郵件存在時由副本、標籤與 MIME 部分計算出的旗標；孤兒的旗標都是否。</summary>
internal readonly record struct MessageFlags(bool Visible, bool Unread, bool Starred, bool Draft, bool HasAttachments);

/// <summary>
/// 一份有效副本：所在的資料夾、它的角色與副本的旗標，加上指認它是哪一份副本所需的資料。
/// 已確認的副本有世代與 UID；待定副本（日誌中的搬移在目的地產生、伺服器還沒指派 UID 的副本）
/// 的世代與 UID 是 0，改以產生它的操作指認。本機封存的副本與本機草稿郵件的本機副本沒有伺服器的識別，
/// 世代、UID 與產生它的操作都是 0，任何操作的目標都比對不到它們。
/// </summary>
internal readonly record struct PlacementFacts(long Folder, string Role, long Flags, long Epoch, long Uid, long PendingFrom);

/// <summary>計算討論串彙總所需的一封存在的郵件。</summary>
internal sealed record ThreadMessage(
    long Id,
    long ReceivedAt,
    string Subject,
    string? Snippet,
    MessageFlags Flags,
    IReadOnlyList<EmailAddress> From,
    IReadOnlyList<EmailAddress> To,
    IReadOnlyList<EmailAddress> Cc)
{
    public List<PlacementFacts> Placements { get; } = [];

    public List<long> Labels { get; } = [];
}

/// <summary>討論串的彙總欄位。</summary>
internal sealed record ThreadSummaryRow(
    string Subject,
    string? Snippet,
    string Senders,
    string Recipients,
    long MessageCount,
    long UnreadCount,
    long StarredCount,
    long DraftCount,
    bool HasAttachments);

/// <summary>討論串在一個集合中的成員關係列。</summary>
internal readonly record struct MembershipRow(long MessageCount, long UnreadCount, long LastMessageAt, bool IsStarred, bool HasAttachments);

/// <summary>
/// 郵件旗標、成員關係與討論串彙總的規則。只依輸入計算，不讀寫資料庫。
/// 副本與標籤一律是投影後的有效副本與有效標籤，所以只有待定副本的郵件也存在。
/// </summary>
internal static class MailRules
{
    /// <summary>本機副本的旗標：已讀與草稿。</summary>
    public const long LocalCopyFlags = (long)(PlacementFlagSet.Seen | PlacementFlagSet.Draft);

    /// <summary>
    /// 編輯中草稿的本機草稿郵件的有效副本：在帳號草稿角色的集合（資料夾或標籤）中，帳號沒有這種集合時在所有郵件檢視集合；
    /// 旗標是已讀與草稿。它沒有世代、UID，也不是待定副本，所以任何操作的目標都比對不到它；
    /// 它只在重算時加入，操作的策略讀取的副本中沒有它。
    /// </summary>
    /// <param name="collection">本機副本所在的集合。</param>
    /// <param name="role">那個集合的角色（草稿，或所有郵件檢視集合的角色）。</param>
    public static PlacementFacts LocalCopy(long collection, string role) => new(collection, role, LocalCopyFlags, Epoch: 0, Uid: 0, PendingFrom: 0);

    /// <summary>
    /// 被取代的伺服器副本：郵件依旗標是草稿、不是本機草稿郵件自己，而且同一帳號中有一份編輯中、已捨棄或已提交的草稿
    /// 與它有相同的 Message-ID。它的副本照常保存，所以不是孤兒；但不計入成員關係、討論串的彙總與討論串內容，
    /// 草稿在清單中只以本機草稿郵件出現一次，已提交（倒數與延後寄送中）的草稿則不出現。
    /// </summary>
    /// <param name="flags">郵件的旗標（孤兒的旗標都是否，所以孤兒不會被取代）。</param>
    /// <param name="isLocalDraftMessage">郵件是本機草稿郵件。</param>
    /// <param name="sharesMessageIdWithDraft">同一帳號中有編輯中、已捨棄或已提交的草稿與它有相同的 Message-ID。</param>
    public static bool IsSuperseded(MessageFlags flags, bool isLocalDraftMessage, bool sharesMessageIdWithDraft) =>
        flags.Draft && !isLocalDraftMessage && sharesMessageIdWithDraft;

    /// <summary>
    /// 郵件的旗標。可見：至少一份有效副本不在垃圾桶或垃圾郵件。草稿：可見，而且任一副本有草稿旗標、
    /// 在草稿角色的資料夾，或帶有草稿角色的標籤。未讀：不是草稿，而且任一副本沒有已讀旗標。
    /// 星號：任一副本有星號旗標。有附件：任一 MIME 部分是附件。沒有有效副本的郵件（孤兒）全部為否。
    /// </summary>
    public static MessageFlags ComputeFlags(IReadOnlyCollection<PlacementFacts> placements, bool hasDraftLabel, bool hasAttachmentPart)
    {
        if (placements.Count == 0)
        {
            return default;
        }

        bool visible = placements.Any(p => p.Role is not (MailSql.TrashRole or MailSql.JunkRole));
        bool draft = visible
            && (hasDraftLabel || placements.Any(p => (p.Flags & (long)PlacementFlagSet.Draft) != 0 || p.Role == MailSql.DraftsRole));
        bool unread = !draft && placements.Any(p => (p.Flags & (long)PlacementFlagSet.Seen) == 0);
        bool starred = placements.Any(p => (p.Flags & (long)PlacementFlagSet.Flagged) != 0);
        return new MessageFlags(visible, unread, starred, draft, hasAttachmentPart);
    }

    /// <summary>
    /// 一封存在的郵件出現在哪些集合。成員關係只由這個函式計算：每份有效副本所在的資料夾；
    /// 有有效副本在所有郵件資料夾時，它的每個有效標籤；可見而且有星號時，帳號的星號檢視集合；可見時，帳號的所有郵件檢視集合。
    /// </summary>
    public static void AddMemberships(ThreadMessage message, AccountViews views, ISet<long> collections)
    {
        if (message.Placements.Count == 0)
        {
            return;
        }

        bool inAllMail = false;
        foreach (PlacementFacts placement in message.Placements)
        {
            collections.Add(placement.Folder);
            inAllMail |= placement.Role == MailSql.AllRole;
        }

        if (inAllMail)
        {
            foreach (long label in message.Labels)
            {
                collections.Add(label);
            }
        }

        if (message.Flags.Visible && message.Flags.Starred)
        {
            collections.Add(views.Starred);
        }

        if (message.Flags.Visible)
        {
            collections.Add(views.AllMail);
        }
    }

    /// <summary>
    /// 討論串的彙總，只計算存在的郵件。主旨取收信時間最早（相同時識別碼最小）的郵件；摘要取收信時間最晚的非草稿郵件，
    /// 沒有時取最晚的草稿；寄件者是非草稿郵件的 From，收件者是帳號本身寄出的非草稿郵件的 To 與 Cc，
    /// 兩者都依收信時間由舊到新、以位址（不分大小寫）去重，並排除帳號本身的位址。
    /// </summary>
    /// <param name="messages">討論串中存在的郵件。</param>
    /// <param name="own">
    /// 帳號本身的位址：帳號與它所有寄件身分的位址，以等價形式比較（不分大小寫、去掉本機部分的 <c>+</c> 標記），
    /// 所以以別名寄出的郵件也算帳號本身寄出的。
    /// </param>
    public static ThreadSummaryRow Summarize(IReadOnlyList<ThreadMessage> messages, MyAddresses own)
    {
        ThreadMessage[] ordered = [.. messages.OrderBy(m => m.ReceivedAt).ThenBy(m => m.Id)];
        ThreadMessage? latest = ordered.LastOrDefault(m => !m.Flags.Draft) ?? ordered.LastOrDefault();

        var senders = new List<EmailAddress>();
        var recipients = new List<EmailAddress>();
        var seenSenders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenRecipients = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ThreadMessage message in ordered.Where(m => !m.Flags.Draft))
        {
            foreach (EmailAddress from in message.From)
            {
                if (!own.IsMe(from.Address) && seenSenders.Add(from.Address))
                {
                    senders.Add(from);
                }
            }

            if (message.From.Any(own.IsMe))
            {
                foreach (EmailAddress to in message.To.Concat(message.Cc))
                {
                    if (!own.IsMe(to.Address) && seenRecipients.Add(to.Address))
                    {
                        recipients.Add(to);
                    }
                }
            }
        }

        return new ThreadSummaryRow(
            ordered.Length > 0 ? ordered[0].Subject : string.Empty,
            latest?.Snippet,
            MailJson.List(senders),
            MailJson.List(recipients),
            ordered.Length,
            ordered.Count(m => m.Flags.Unread),
            ordered.Count(m => m.Flags.Starred),
            ordered.Count(m => m.Flags.Draft),
            ordered.Any(m => m.Flags.HasAttachments));
    }

    /// <summary>
    /// 討論串在各集合的成員關係列：屬於該集合的郵件數與未讀數；最後時間是其中非草稿郵件的最大收信時間，
    /// 都是草稿時取草稿的最大收信時間；星號與有附件複製討論串的值。郵件數為 0 的集合沒有列。
    /// </summary>
    public static Dictionary<long, MembershipRow> Memberships(IReadOnlyList<ThreadMessage> messages, AccountViews views, ThreadSummaryRow summary)
    {
        var tallies = new Dictionary<long, (long Count, long Unread, long? LastSent, long? LastDraft)>();
        var collections = new HashSet<long>();
        foreach (ThreadMessage message in messages)
        {
            collections.Clear();
            AddMemberships(message, views, collections);
            foreach (long collection in collections)
            {
                (long count, long unread, long? lastSent, long? lastDraft) = tallies.GetValueOrDefault(collection);
                if (message.Flags.Draft)
                {
                    lastDraft = Math.Max(lastDraft ?? long.MinValue, message.ReceivedAt);
                }
                else
                {
                    lastSent = Math.Max(lastSent ?? long.MinValue, message.ReceivedAt);
                }

                tallies[collection] = (count + 1, unread + (message.Flags.Unread ? 1 : 0), lastSent, lastDraft);
            }
        }

        bool starred = summary.StarredCount > 0;
        return tallies.ToDictionary(
            t => t.Key,
            t => new MembershipRow(t.Value.Count, t.Value.Unread, (t.Value.LastSent ?? t.Value.LastDraft)!.Value, starred, summary.HasAttachments));
    }
}
