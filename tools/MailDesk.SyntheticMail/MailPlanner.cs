using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.SyntheticMail;

/// <summary>
/// 由參數決定整個資料集：帳號與資料夾、討論串與郵件、副本與旗標、標籤。只使用以種子建立的亂數與基準時刻，
/// 所以同一組參數一定得到同一份計畫。
/// </summary>
/// <remarks>
/// 討論串的長度有長尾：大多一到三封，少數數十封。回覆、全部回覆與轉寄都帶 In-Reply-To 與完整的 References 鏈。
/// 收信時間分布在基準時刻之前的三年內、越近期越密集。郵件依收信時間由新到舊寫入，與歷史回補的順序相同，
/// 所以回覆常比它回覆的郵件先寫入，歸入討論串要靠 References 中的值。
/// </remarks>
internal sealed class MailPlanner
{
    private static readonly TimeSpan Period = TimeSpan.FromDays(1095);

    private readonly SyntheticMailOptions _options;
    private readonly Random _random;
    private readonly List<EmailAddress> _people;
    private readonly List<PlannedMessage> _messages = [];
    private int _threads;

    private MailPlanner(SyntheticMailOptions options)
    {
        _options = options;
        _random = new Random(options.Seed);
        _people = People(_random, 400);
    }

    public static MailPlan Create(SyntheticMailOptions options)
    {
        var planner = new MailPlanner(options);
        List<PlannedAccount> accounts = planner.Accounts();
        while (planner._messages.Count < options.MessageCount)
        {
            planner.Thread(planner.PickAccount(accounts), options.MessageCount - planner._messages.Count);
        }

        AssignUids(planner._messages);

        // 依收信時間由新到舊寫入，與歷史回補相同
        PlannedMessage[] writeOrder = [.. planner._messages.OrderByDescending(m => m.ReceivedAt).ThenByDescending(m => m.Index)];
        return new MailPlan(accounts, writeOrder, planner._threads);
    }

    private List<PlannedAccount> Accounts()
    {
        var accounts = new List<PlannedAccount>();
        int ordinal = 0;
        for (int index = 0; index < _options.AccountCount; index++)
        {
            PlannedAccount account;
            if (index == 0)
            {
                // 使用標籤的帳號：郵件只在所有郵件、垃圾郵件或垃圾桶三個資料夾，其他分類都是標籤
                account = new PlannedAccount(index, new EmailAddress("林雅婷", "yating.lin@example.com"), usesLabels: true, "/");
                account.Add(CollectionKind.Folder, "[Gmail]/All Mail", CollectionRole.All, ordinal++);
                account.Add(CollectionKind.Folder, "[Gmail]/Spam", CollectionRole.Junk, ordinal++);
                account.Add(CollectionKind.Folder, "[Gmail]/Trash", CollectionRole.Trash, ordinal++);
                account.Add(CollectionKind.Label, "INBOX", CollectionRole.Inbox, ordinal++);
                account.Add(CollectionKind.Label, "[Gmail]/Sent Mail", CollectionRole.Sent, ordinal++);
                account.Add(CollectionKind.Label, "[Gmail]/Drafts", CollectionRole.Drafts, ordinal++);
                foreach (string path in (string[])["Work", "Work/Projects", "Work/Projects/Alpha", "Personal", "Receipts", "旅遊", "財務", "財務/報帳"])
                {
                    account.Topics.Add(account.Add(CollectionKind.Label, path, CollectionRole.General, ordinal++));
                }

                account.Newsletters = account.Add(CollectionKind.Label, "Newsletters", CollectionRole.General, ordinal++);
            }
            else if (index % 2 == 1)
            {
                // 以斜線分隔、角色資料夾在最上層的伺服器
                string address = index == 1 ? "yating.lin@corp.example.net" : string.Create(CultureInfo.InvariantCulture, $"user{index}@corp.example.net");
                account = new PlannedAccount(index, new EmailAddress("Yating Lin", address), usesLabels: false, "/");
                account.Add(CollectionKind.Folder, "INBOX", CollectionRole.Inbox, ordinal++);
                account.Add(CollectionKind.Folder, "Sent", CollectionRole.Sent, ordinal++);
                account.Add(CollectionKind.Folder, "Drafts", CollectionRole.Drafts, ordinal++);
                account.Add(CollectionKind.Folder, "Archive", CollectionRole.Archive, ordinal++);
                account.Add(CollectionKind.Folder, "Junk", CollectionRole.Junk, ordinal++);
                account.Add(CollectionKind.Folder, "Trash", CollectionRole.Trash, ordinal++);
                foreach (string path in (string[])["INBOX/Projects", "INBOX/Projects/2025", "Clients", "Clients/範例科技", "Clients/示範國際", "財務"])
                {
                    account.Topics.Add(account.Add(CollectionKind.Folder, path, CollectionRole.General, ordinal++));
                }

                account.Newsletters = account.Add(CollectionKind.Folder, "Newsletters", CollectionRole.General, ordinal++);
            }
            else
            {
                // 以句點分隔、所有資料夾都在收件匣之下的伺服器
                string address = index == 2 ? "yating@example.org" : string.Create(CultureInfo.InvariantCulture, $"user{index}@example.org");
                account = new PlannedAccount(index, new EmailAddress("雅婷", address), usesLabels: false, ".");
                account.Add(CollectionKind.Folder, "INBOX", CollectionRole.Inbox, ordinal++);
                account.Add(CollectionKind.Folder, "INBOX.Sent", CollectionRole.Sent, ordinal++);
                account.Add(CollectionKind.Folder, "INBOX.Drafts", CollectionRole.Drafts, ordinal++);
                account.Add(CollectionKind.Folder, "INBOX.Archive", CollectionRole.Archive, ordinal++);
                account.Add(CollectionKind.Folder, "INBOX.Junk", CollectionRole.Junk, ordinal++);
                account.Add(CollectionKind.Folder, "INBOX.Trash", CollectionRole.Trash, ordinal++);
                foreach (string path in (string[])["INBOX.家庭", "INBOX.旅遊", "INBOX.旅遊.2025日本", "INBOX.購物"])
                {
                    account.Topics.Add(account.Add(CollectionKind.Folder, path, CollectionRole.General, ordinal++));
                }

                account.Newsletters = account.Add(CollectionKind.Folder, "INBOX.訂閱", CollectionRole.General, ordinal++);
            }

            accounts.Add(account);
        }

        return accounts;
    }

    /// <summary>第一個帳號（使用標籤）約佔四成五，其餘帳號平分。</summary>
    private PlannedAccount PickAccount(List<PlannedAccount> accounts)
    {
        if (accounts.Count == 1)
        {
            return accounts[0];
        }

        double roll = _random.NextDouble();
        return roll < 0.45 ? accounts[0] : accounts[1 + (int)((roll - 0.45) / 0.55 * (accounts.Count - 1))];
    }

    /// <summary>產生一個討論串，郵件數不超過 <paramref name="remaining"/>。</summary>
    private void Thread(PlannedAccount account, int remaining)
    {
        int thread = _threads++;
        double roll = _random.NextDouble();
        if (roll < 0.10)
        {
            Newsletter(account, thread);
        }
        else if (roll < 0.15)
        {
            Notification(account, thread);
        }
        else if (roll < 0.17)
        {
            NoteToSelf(account, thread);
        }
        else
        {
            Conversation(account, thread, Math.Min(remaining, ThreadLength()));
        }
    }

    /// <summary>長尾分布：一封五成五、兩到三封三成、四到六封近一成，七到十五封與十六到六十封是少數。</summary>
    private int ThreadLength()
    {
        double roll = _random.NextDouble();
        return roll switch
        {
            < 0.55 => 1,
            < 0.75 => 2,
            < 0.85 => 3,
            < 0.94 => 4 + _random.Next(3),
            < 0.985 => 7 + _random.Next(9),
            _ => 16 + (int)(44 * Math.Pow(_random.NextDouble(), 2)),
        };
    }

    private void Conversation(PlannedAccount account, int thread, int length)
    {
        bool english = _random.NextDouble() < 0.3;
        string subject = MessageText.Subject(_random, english);
        List<EmailAddress> others = Participants();
        bool trashed = _random.NextDouble() < 0.03;
        bool starred = _random.NextDouble() < 0.05;
        bool attachments = _random.NextDouble() < 0.15;

        // 最後一封有機率是尚未寄出的回覆草稿
        bool endsWithDraft = length > 1 && _random.NextDouble() < 0.04;
        PlannedCollection home = Home(account);
        List<PlannedCollection> labels = TopicLabels(account);
        bool inInbox = _random.NextDouble() < 0.65;

        List<TimeSpan> offsets = Offsets(length);
        DateTimeOffset start = Start(offsets[^1]);
        string? threadId = null;
        var conversation = new List<PlannedMessage>(length);
        for (int i = 0; i < length; i++)
        {
            DateTimeOffset received = start + offsets[i];
            bool draft = endsWithDraft && i == length - 1;
            PlannedMessage message;
            if (i == 0)
            {
                bool fromSelf = _random.NextDouble() < 0.25;
                EmailAddress from = fromSelf ? account.Self : others[0];
                List<EmailAddress> to = fromSelf ? [others[0]] : [account.Self];
                List<EmailAddress> cc = [.. others.Skip(1).Where(_ => _random.NextDouble() < 0.5)];
                message = Message(account, thread, MessageKind.New, null, english, subject, from, to, cc, received, ref threadId,
                    attachments && _random.NextDouble() < 0.6);
            }
            else
            {
                PlannedMessage parent = i >= 3 && _random.NextDouble() < 0.2 ? conversation[_random.Next(i - 1)] : conversation[i - 1];
                message = Reply(account, thread, parent, others, subject, english, received, draft, ref threadId, attachments && _random.NextDouble() < 0.2);
            }

            conversation.Add(message);
            Place(account, message, draft, trashed, home, labels, inInbox, starred && (i == length - 1 || _random.NextDouble() < 0.2));
        }
    }

    private PlannedMessage Reply(
        PlannedAccount account,
        int thread,
        PlannedMessage parent,
        List<EmailAddress> others,
        string subject,
        bool english,
        DateTimeOffset received,
        bool draft,
        ref string? threadId,
        bool attachments)
    {
        double roll = _random.NextDouble();
        MessageKind kind = draft ? MessageKind.Reply : roll < 0.6 ? MessageKind.Reply : roll < 0.9 ? MessageKind.ReplyAll : MessageKind.Forward;
        EmailAddress[] audience = [.. parent.Header.Addresses.To.Concat(parent.Header.Addresses.Cc).Where(a => !Same(a, parent.From))];
        EmailAddress from;
        if (draft || (!Same(parent.From, account.Self) && audience.Any(a => Same(a, account.Self)) && _random.NextDouble() < 0.45))
        {
            from = account.Self;
        }
        else
        {
            EmailAddress[] candidates = [.. audience.Where(a => !Same(a, account.Self))];
            from = candidates.Length > 0 ? candidates[_random.Next(candidates.Length)] : others[_random.Next(others.Count)];
            if (Same(from, parent.From))
            {
                from = account.Self;
            }
        }

        List<EmailAddress> to;
        List<EmailAddress> cc = [];
        if (kind == MessageKind.Forward)
        {
            to = [_people[_random.Next(_people.Count)]];
        }
        else
        {
            to = [parent.From];
            if (kind == MessageKind.ReplyAll)
            {
                cc = [.. audience.Where(a => !Same(a, from)).DistinctBy(a => a.Address)];
            }
        }

        // 不是自己寄出的郵件一定寄給了自己，否則它不會出現在這個信箱
        if (!Same(from, account.Self) && !to.Concat(cc).Any(a => Same(a, account.Self)))
        {
            cc.Add(account.Self);
        }

        string prefix = kind == MessageKind.Forward ? "FW: " : english ? "Re: " : "RE: ";
        PlannedMessage message = Message(account, thread, kind, parent, english, prefix + subject, from, to, cc, received, ref threadId, attachments);
        if (Same(from, account.Self) && !draft)
        {
            // 自己回覆或轉寄之後，原郵件帶有已回覆或已轉寄的旗標
            foreach (PlannedPlacement placement in parent.Placements)
            {
                placement.Flags |= kind == MessageKind.Forward ? PlacementFlagSet.Forwarded : PlacementFlagSet.Answered;
            }
        }

        return message;
    }

    /// <summary>電子報：數十 KB 的 HTML，放在電子報的資料夾或標籤，一成在垃圾郵件。</summary>
    private void Newsletter(PlannedAccount account, int thread)
    {
        string name = Vocabulary.Newsletters[_random.Next(Vocabulary.Newsletters.Length)];
        string domain = Vocabulary.Domains[_random.Next(Vocabulary.Domains.Length)];
        var from = new EmailAddress(name, "newsletter@" + domain);
        bool english = name.All(char.IsAscii);
        DateTimeOffset received = Start(TimeSpan.Zero);
        string subject = english
            ? string.Create(CultureInfo.InvariantCulture, $"{name} #{_random.Next(1, 300)}: {MessageText.Subject(_random, english: true)}")
            : string.Create(CultureInfo.InvariantCulture, $"【{name}】第 {_random.Next(1, 300)} 期：{MessageText.Subject(_random, english: false)}");
        string? threadId = null;
        PlannedMessage message = Message(account, thread, MessageKind.Newsletter, null, english, subject, from, [account.Self], [], received, ref threadId, attachments: false);
        bool junk = _random.NextDouble() < 0.10;
        PlacementFlagSet flags = Unread(received) ? PlacementFlagSet.None : PlacementFlagSet.Seen;
        if (junk)
        {
            message.Placements.Add(new PlannedPlacement(account.Junk, flags));
        }
        else if (account.UsesLabels)
        {
            message.Placements.Add(new PlannedPlacement(account.Archive, flags));
            message.Labels.Add(account.Newsletters!);
            if (_random.NextDouble() < 0.3)
            {
                message.Labels.Add(account.Inbox);
            }
        }
        else
        {
            message.Placements.Add(new PlannedPlacement(_random.NextDouble() < 0.7 ? account.Newsletters! : account.Inbox, flags));
        }
    }

    /// <summary>系統通知：簡短的英文純文字，部分沒有 Message-ID，兩成在垃圾郵件。</summary>
    private void Notification(PlannedAccount account, int thread)
    {
        string domain = Vocabulary.Domains[_random.Next(Vocabulary.Domains.Length)];
        var from = new EmailAddress(null, Vocabulary.ServiceMailboxes[_random.Next(Vocabulary.ServiceMailboxes.Length)] + "@" + domain);
        DateTimeOffset received = Start(TimeSpan.Zero);
        string subject = string.Create(CultureInfo.InvariantCulture, $"[{domain}] {MessageText.Subject(_random, english: true)} #{_random.Next(10_000, 99_999)}");
        string? threadId = null;
        PlannedMessage message = Message(account, thread, MessageKind.Notification, null, english: true, subject, from, [account.Self], [], received, ref threadId,
            attachments: false, withoutMessageId: _random.NextDouble() < 0.3);
        PlacementFlagSet flags = Unread(received) ? PlacementFlagSet.None : PlacementFlagSet.Seen;
        PlannedCollection folder = _random.NextDouble() < 0.2 ? account.Junk : account.UsesLabels ? account.Archive : account.Inbox;
        message.Placements.Add(new PlannedPlacement(folder, flags));
        if (account.UsesLabels && folder == account.Archive)
        {
            message.Labels.Add(account.Inbox);
        }
    }

    /// <summary>
    /// 寄給自己的郵件。一般帳號：寄件備份一份、收件匣兩份（伺服器重複保存，同一個資料夾兩份副本）；
    /// 使用標籤的帳號：一份副本，同時帶有收件匣與寄件備份的標籤。少數是還沒寄出的草稿。
    /// </summary>
    private void NoteToSelf(PlannedAccount account, int thread)
    {
        bool draft = _random.NextDouble() < 0.25;
        bool english = _random.NextDouble() < 0.3;
        DateTimeOffset received = Start(TimeSpan.Zero);
        string? threadId = null;
        PlannedMessage message = Message(account, thread, MessageKind.New, null, english, MessageText.Subject(_random, english), account.Self,
            draft ? [] : [account.Self], [], received, ref threadId, attachments: _random.NextDouble() < 0.3);
        bool starred = _random.NextDouble() < 0.1;
        PlacementFlagSet star = starred ? PlacementFlagSet.Flagged : PlacementFlagSet.None;
        if (draft)
        {
            message.Placements.Add(new PlannedPlacement(account.UsesLabels ? account.Archive : account.Drafts, PlacementFlagSet.Seen | PlacementFlagSet.Draft | star));
            if (account.UsesLabels)
            {
                message.Labels.Add(account.Drafts);
            }
        }
        else if (account.UsesLabels)
        {
            message.Placements.Add(new PlannedPlacement(account.Archive, PlacementFlagSet.Seen | star));
            message.Labels.Add(account.Inbox);
            message.Labels.Add(account.Sent);
        }
        else
        {
            message.Placements.Add(new PlannedPlacement(account.Sent, PlacementFlagSet.Seen));
            message.Placements.Add(new PlannedPlacement(account.Inbox, PlacementFlagSet.Seen | star));
            message.Placements.Add(new PlannedPlacement(account.Inbox, Unread(received) ? PlacementFlagSet.None : PlacementFlagSet.Seen));
        }
    }

    /// <summary>依角色與討論串的歸屬決定郵件的副本、旗標與標籤。</summary>
    private void Place(
        PlannedAccount account,
        PlannedMessage message,
        bool draft,
        bool trashed,
        PlannedCollection home,
        List<PlannedCollection> labels,
        bool inInbox,
        bool starred)
    {
        bool fromSelf = Same(message.From, account.Self);
        PlacementFlagSet seen = fromSelf || draft || !Unread(message.ReceivedAt) ? PlacementFlagSet.Seen : PlacementFlagSet.None;
        PlacementFlagSet flags = seen | (starred ? PlacementFlagSet.Flagged : PlacementFlagSet.None) | (draft ? PlacementFlagSet.Draft : PlacementFlagSet.None);
        if (trashed && !draft)
        {
            message.Placements.Add(new PlannedPlacement(account.Trash, flags | PlacementFlagSet.Seen));
            return;
        }

        if (account.UsesLabels)
        {
            message.Placements.Add(new PlannedPlacement(account.Archive, flags));
            if (draft)
            {
                message.Labels.Add(account.Drafts);
                return;
            }

            if (fromSelf)
            {
                message.Labels.Add(account.Sent);
            }
            else if (inInbox)
            {
                message.Labels.Add(account.Inbox);
            }

            message.Labels.AddRange(labels);
            return;
        }

        message.Placements.Add(new PlannedPlacement(draft ? account.Drafts : fromSelf ? account.Sent : home, flags));
    }

    private PlannedMessage Message(
        PlannedAccount account,
        int thread,
        MessageKind kind,
        PlannedMessage? parent,
        bool english,
        string subject,
        EmailAddress from,
        List<EmailAddress> to,
        List<EmailAddress> cc,
        DateTimeOffset received,
        ref string? threadId,
        bool attachments,
        bool withoutMessageId = false)
    {
        int index = _messages.Count;
        string domain = from.Address[(from.Address.IndexOf('@', StringComparison.Ordinal) + 1)..];
        string? messageId = withoutMessageId
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"<{received:yyyyMMddHHmmss}.{_random.NextInt64(1L << 40):x10}.{index}@{domain}>");

        // 使用標籤的帳號：X-GM-MSGID 大致隨時間遞增，討論串的 X-GM-THRID 是第一封郵件的 X-GM-MSGID
        string? providerMessageId = null;
        if (account.UsesLabels)
        {
            providerMessageId = ((received.ToUnixTimeMilliseconds() << 20) + (index & 0xFFFFF)).ToString(CultureInfo.InvariantCulture);
            threadId ??= providerMessageId;
        }

        // 少數郵件沒有 Date 標頭，識別鍵與收信時間要退回其他資料
        DateTimeOffset? date = messageId is not null && _random.NextDouble() < 0.003 ? null : received - TimeSpan.FromSeconds(_random.Next(1, 180));
        List<EmailAddress> bcc = Same(from, account.Self) && kind != MessageKind.Newsletter && _random.NextDouble() < 0.05
            ? [_people[_random.Next(_people.Count)]]
            : [];

        BodyShape shape = kind == MessageKind.Newsletter ? BodyShape.Newsletter
            : kind == MessageKind.Notification || _random.NextDouble() < 0.3 ? BodyShape.Plain
            : BodyShape.Alternative;
        bool mixed = attachments || (shape == BodyShape.Alternative && _random.NextDouble() < 0.05);
        int textLength = kind switch
        {
            MessageKind.Notification => 120 + _random.Next(400),
            MessageKind.Newsletter => 200 + _random.Next(400),
            _ => (int)Math.Clamp(Math.Exp(6.6 + (0.75 * Normal())), 80, 3000),
        };
        int htmlLength = shape == BodyShape.Newsletter ? 20_000 + _random.Next(60_000) : 0;
        string? inline = shape != BodyShape.Plain && mixed && !attachments
            ? string.Create(CultureInfo.InvariantCulture, $"image{index:x}@{domain}")
            : null;

        var parts = new List<MessagePart>();
        // multipart/mixed 之中：純文字與 HTML 在 multipart/alternative（1.1、1.2），只有純文字時它就是第一個部分
        string plainSection = mixed && shape != BodyShape.Plain ? "1.1" : "1";
        string? htmlSection = shape == BodyShape.Plain ? null : mixed ? "1.2" : "2";
        int bytesPerCharacter = english ? 1 : 3;
        parts.Add(new MessagePart(plainSection, "text/plain", PartRole.Body) { Charset = "utf-8", Size = textLength * bytesPerCharacter * 2 });
        if (htmlSection is not null)
        {
            parts.Add(new MessagePart(htmlSection, "text/html", PartRole.Body) { Charset = "utf-8", Size = htmlLength > 0 ? htmlLength : (textLength * bytesPerCharacter * 3) + 900 });
        }

        if (inline is not null)
        {
            parts.Add(new MessagePart("2", "image/png", PartRole.Inline) { ContentId = inline, FileName = "image001.png", Size = 4_000 + _random.Next(60_000) });
        }

        if (attachments)
        {
            int count = 1 + (int)(3 * Math.Pow(_random.NextDouble(), 2));
            for (int a = 0; a < count; a++)
            {
                string name = Vocabulary.AttachmentNames[_random.Next(Vocabulary.AttachmentNames.Length)];
                parts.Add(new MessagePart((a + 2).ToString(CultureInfo.InvariantCulture), ContentType(name), PartRole.Attachment)
                {
                    FileName = name,
                    Size = (long)(20_000 * Math.Exp(_random.NextDouble() * 5.5)),
                });
            }
        }

        IReadOnlyList<string> references = parent is null ? [] : [.. parent.Header.References, parent.Header.MessageIdHeader!];
        var header = new IncomingMessage
        {
            ProviderMessageId = providerMessageId,
            ProviderThreadId = account.UsesLabels ? threadId : null,
            MessageIdHeader = messageId,
            InReplyTo = parent is null ? [] : [parent.Header.MessageIdHeader!],
            References = references,
            Subject = subject,
            Addresses = new MessageAddresses
            {
                From = [from],
                To = to,
                Cc = cc,
                Bcc = bcc,
                ReplyTo = kind == MessageKind.Newsletter ? [new EmailAddress(null, "reply@" + domain)] : [],
            },
            Date = date,
            ReceivedAt = received,
            Size = 1_500 + parts.Sum(p => p.Size ?? 0),
            Parts = parts,
        };

        var message = new PlannedMessage
        {
            Index = index,
            Account = account,
            Thread = thread,
            Kind = kind,
            Parent = parent,
            English = english,
            Header = header,
            Body = shape,
            TextLength = textLength,
            HtmlLength = htmlLength,

            // 一年以前的郵件有少數只有標頭（內文尚未下載）
            HeadersOnly = received < _options.Origin - TimeSpan.FromDays(365) && _random.NextDouble() < 0.04,
            InlineImage = inline,
            BodySections = (plainSection, htmlSection),
        };
        _messages.Add(message);
        return message;
    }

    private static string ContentType(string fileName) => Path.GetExtension(fileName) switch
    {
        ".pdf" => "application/pdf",
        ".png" => "image/png",
        ".jpg" => "image/jpeg",
        ".zip" => "application/zip",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        _ => "application/octet-stream",
    };

    /// <summary>一般帳號中討論串收到的郵件放在哪個資料夾：收件匣、封存，或某個一般資料夾。</summary>
    private PlannedCollection Home(PlannedAccount account)
    {
        double roll = _random.NextDouble();
        return roll < 0.55 ? account.Inbox : roll < 0.75 || account.Topics.Count == 0 ? account.Archive : account.Topics[_random.Next(account.Topics.Count)];
    }

    /// <summary>使用標籤的帳號中討論串帶有的使用者標籤：多數沒有，少數一到兩個。</summary>
    private List<PlannedCollection> TopicLabels(PlannedAccount account)
    {
        if (!account.UsesLabels || account.Topics.Count == 0)
        {
            return [];
        }

        double roll = _random.NextDouble();
        int count = roll < 0.30 ? 1 : roll < 0.40 ? 2 : 0;
        var labels = new List<PlannedCollection>();
        while (labels.Count < Math.Min(count, account.Topics.Count))
        {
            PlannedCollection label = account.Topics[_random.Next(account.Topics.Count)];
            if (!labels.Contains(label))
            {
                labels.Add(label);
            }
        }

        return labels;
    }

    /// <summary>除了帳號本身以外的一到五位參與者；常聯絡的人較常出現。</summary>
    private List<EmailAddress> Participants()
    {
        int count = 1 + (int)(4 * Math.Pow(_random.NextDouble(), 2));
        var participants = new List<EmailAddress>(count);
        while (participants.Count < count)
        {
            EmailAddress person = _people[(int)(_people.Count * Math.Pow(_random.NextDouble(), 2))];
            if (!participants.Contains(person))
            {
                participants.Add(person);
            }
        }

        return participants;
    }

    /// <summary>討論串中每封郵件相對於第一封的時間：間隔從幾分鐘到幾天，以秒為單位（與 INTERNALDATE 的精度相同）。</summary>
    private List<TimeSpan> Offsets(int length)
    {
        var offsets = new List<TimeSpan>(length) { TimeSpan.Zero };
        for (int i = 1; i < length; i++)
        {
            offsets.Add(offsets[^1] + TimeSpan.FromSeconds((long)(60 * (2 + Math.Exp(_random.NextDouble() * 8)))));
        }

        return offsets;
    }

    /// <summary>討論串第一封郵件的時間：整個討論串都在基準時刻之前的三年內，越近期越密集。</summary>
    private DateTimeOffset Start(TimeSpan span)
    {
        TimeSpan room = Period - span - TimeSpan.FromMinutes(1);
        TimeSpan age = room * Math.Pow(_random.NextDouble(), 1.3);
        DateTimeOffset end = _options.Origin - TimeSpan.FromMinutes(1) - age;
        return new DateTimeOffset((end - span).UtcTicks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, TimeSpan.Zero);
    }

    /// <summary>收到的郵件未讀的機率隨時間降低：兩週內一半、兩個月內一成五、更早的少數。</summary>
    private bool Unread(DateTimeOffset received)
    {
        TimeSpan age = _options.Origin - received;
        double chance = age < TimeSpan.FromDays(14) ? 0.5 : age < TimeSpan.FromDays(60) ? 0.15 : 0.03;
        return _random.NextDouble() < chance;
    }

    private double Normal() =>
        Math.Sqrt(-2 * Math.Log(1 - _random.NextDouble())) * Math.Cos(2 * Math.PI * _random.NextDouble());

    /// <summary>依收信時間由舊到新，在每個資料夾中依序指派 UID。</summary>
    private static void AssignUids(List<PlannedMessage> messages)
    {
        foreach (PlannedMessage message in messages.OrderBy(m => m.ReceivedAt).ThenBy(m => m.Index))
        {
            foreach (PlannedPlacement placement in message.Placements)
            {
                placement.Uid = ++placement.Folder.LastUid;
            }
        }
    }

    /// <summary>聯絡人：中文或英文的顯示名稱，位址只用保留給範例的網域。</summary>
    private static List<EmailAddress> People(Random random, int count)
    {
        var people = new List<EmailAddress>(count);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (people.Count < count)
        {
            (string surname, string latin) = Vocabulary.Surnames[random.Next(Vocabulary.Surnames.Length)];
            string given = Vocabulary.EnglishGivenNames[random.Next(Vocabulary.EnglishGivenNames.Length)];
            string domain = Vocabulary.Domains[random.Next(Vocabulary.Domains.Length)];
            string address = string.Create(CultureInfo.InvariantCulture, $"{given}.{latin}@{domain}");
            if (!used.Add(address))
            {
                address = string.Create(CultureInfo.InvariantCulture, $"{given}.{latin}{used.Count}@{domain}");
                used.Add(address);
            }

            string name = random.NextDouble() < 0.3
                ? string.Create(CultureInfo.InvariantCulture, $"{char.ToUpperInvariant(given[0])}{given[1..]} {char.ToUpperInvariant(latin[0])}{latin[1..]}")
                : surname + Vocabulary.GivenNameCharacters[random.Next(Vocabulary.GivenNameCharacters.Length)]
                    + Vocabulary.GivenNameCharacters[random.Next(Vocabulary.GivenNameCharacters.Length)];
            people.Add(new EmailAddress(random.NextDouble() < 0.05 ? null : name, address));
        }

        return people;
    }

    private static bool Same(EmailAddress a, EmailAddress b) => string.Equals(a.Address, b.Address, StringComparison.OrdinalIgnoreCase);
}
