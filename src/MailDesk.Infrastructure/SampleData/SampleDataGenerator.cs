using System.Globalization;
using System.Text;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;

namespace MailDesk.Infrastructure.SampleData;

/// <summary>範例帳號中的一個資料夾或標籤；<paramref name="Parent"/> 為 <see langword="null"/> 表示最上層。</summary>
internal sealed record SampleFolder(FolderId Id, string Name, FolderRole Role, bool IsLabel, FolderId? Parent = null);

/// <summary>範例帳號與它的資料夾，資料夾依顯示順序排列，子資料夾緊接在父資料夾之後。</summary>
internal sealed record SampleAccount(Account Account, EmailAddress Self, IReadOnlyList<SampleFolder> Folders);

/// <summary>範例資料中的一個討論串：清單的摘要、所在的資料夾、郵件，以及每封郵件的 MIME 部分。</summary>
internal sealed record SampleThread(
    ThreadSummary Summary,
    IReadOnlySet<FolderId> Folders,
    IReadOnlyList<ThreadMessage> Messages,
    IReadOnlyDictionary<MessageId, MessageBody> Bodies,
    IReadOnlyDictionary<MessageId, SampleMessageContent> Parts);

internal sealed record SampleData(IReadOnlyList<SampleAccount> Accounts, IReadOnlyList<SampleThread> Threads);

/// <summary>一個討論串的郵件、可顯示的內文與 MIME 部分。</summary>
internal sealed record SampleMessages(
    IReadOnlyList<ThreadMessage> Messages,
    IReadOnlyDictionary<MessageId, MessageBody> Bodies,
    IReadOnlyDictionary<MessageId, SampleMessageContent> Parts);

/// <summary>
/// 以固定的亂數種子產生範例資料。時間以呼叫端給的「現在」為基準往回分佈：
/// 最近三週每一天都有討論串，之後到一年多以前較稀疏，讓所有日期群組都有內容；
/// 同樣的「現在」與時區得到完全相同的資料。
/// </summary>
internal sealed class SampleDataGenerator
{
    private const int Seed = 20261201;

    private readonly Random _random = new(Seed);
    private readonly DateTime _localNow;
    private readonly TimeZoneInfo _zone;
    private readonly IReadOnlyList<SampleAccount> _accounts = CreateAccounts();
    private long _nextThread = 1;
    private long _nextMessage = 1;

    private SampleDataGenerator(DateTimeOffset now, TimeZoneInfo zone)
    {
        _zone = zone;
        _localNow = TimeZoneInfo.ConvertTime(now, zone).DateTime;
    }

    public static SampleData Create(DateTimeOffset now, TimeZoneInfo zone) => new SampleDataGenerator(now, zone).Generate();

    /// <summary>依討論串的摘要補上郵件，供以程式新增的討論串使用。</summary>
    public static SampleMessages MessagesFor(ThreadSummary summary, EmailAddress self, long firstMessageId)
    {
        var messages = new List<ThreadMessage>(summary.MessageCount);
        var bodies = new Dictionary<MessageId, MessageBody>();
        var parts = new Dictionary<MessageId, SampleMessageContent>();
        for (int k = 0; k < summary.MessageCount; k++)
        {
            bool last = k == summary.MessageCount - 1;
            EmailAddress from = summary.Senders.Count > 0 ? summary.Senders[k % summary.Senders.Count] : self;
            IReadOnlyList<EmailAddress> to = from == self ? summary.Recipients : [self];
            var id = new MessageId(firstMessageId + k);
            bool downloaded = summary.Snippet is not null;
            IReadOnlyList<AttachmentInfo> attachments = summary.HasAttachments && k == 0
                ? [new AttachmentInfo("attachment.pdf", 48_000, "application/pdf") { Section = "2" }]
                : [];
            messages.Add(new ThreadMessage(
                id,
                from,
                to,
                [],
                summary.LastActivity.AddHours(k - summary.MessageCount + 1),
                summary.IsUnread && last,
                summary.HasDraft && last,
                attachments,
                downloaded ? BodyAvailability.Available : BodyAvailability.HeadersOnly)
            {
                MessageIdHeader = HeaderId(id),
                InReplyTo = k == 0 ? null : HeaderId(new MessageId(id.Value - 1)),
                Snippet = summary.Snippet ?? string.Empty,
            });
            if (downloaded)
            {
                bodies[id] = new MessageBody(id, summary.Snippet!, MessageBodyFormat.PlainText);
            }

            parts[id] = new SampleMessageContent(
                downloaded ? BodyReadState.Available : BodyReadState.NotDownloaded,
                [new SamplePart("1", "text/plain", null, Text(summary.Snippet ?? string.Empty))],
                [],
                [.. attachments.Select(attachment => new SamplePart(attachment.Section, attachment.ContentType, null, default))]);
        }

        return new SampleMessages(messages, bodies, parts);
    }

    /// <summary>範例郵件的 Message-ID：由郵件的識別碼決定，重新產生的資料完全相同。</summary>
    private static string HeaderId(MessageId message) =>
        string.Create(CultureInfo.InvariantCulture, $"<sample-{message.Value}@example.com>");

    private static ReadOnlyMemory<byte> Text(string value) => Encoding.UTF8.GetBytes(value);

    private SampleData Generate()
    {
        var threads = new List<SampleThread>();
        foreach (Plan plan in ShowcasePlans())
        {
            threads.Add(Build(plan));
        }

        foreach (int daysAgo in RandomDayOffsets())
        {
            threads.Add(Build(RandomPlan(daysAgo)));
        }

        return new SampleData(_accounts, threads);
    }

    private static IReadOnlyList<SampleAccount> CreateAccounts()
    {
        var work = new Account(new AccountId(1), "青嶼科技", "yuqing.lin@example.com", 1);
        var personal = new Account(new AccountId(2), "個人信箱", "rain.lin@example.org", 3);
        var side = new Account(new AccountId(3), "Side Project", "hello@example.net", 5);
        return
        [
            new SampleAccount(work, new EmailAddress("林雨晴", work.Address),
            [
                new(new FolderId(101), "收件匣", FolderRole.Inbox, false),
                new(new FolderId(102), "草稿", FolderRole.Drafts, false),
                new(new FolderId(103), "寄件備份", FolderRole.Sent, false),
                new(new FolderId(104), "封存", FolderRole.Archive, false),
                new(new FolderId(105), "垃圾郵件", FolderRole.Junk, false),
                new(new FolderId(106), "垃圾桶", FolderRole.Trash, false),
                new(new FolderId(107), "專案", FolderRole.General, false),
                new(new FolderId(108), "官網改版", FolderRole.General, false, new FolderId(107)),
                new(new FolderId(109), "行動 App", FolderRole.General, false, new FolderId(107)),
                new(new FolderId(110), "測試回報", FolderRole.General, false, new FolderId(109)),
                new(new FolderId(111), "財務", FolderRole.General, false),
                new(new FolderId(112), "報帳", FolderRole.General, false, new FolderId(111)),
            ]),
            new SampleAccount(personal, new EmailAddress("林雨晴", personal.Address),
            [
                new(new FolderId(201), "收件匣", FolderRole.Inbox, false),
                new(new FolderId(202), "草稿", FolderRole.Drafts, false),
                new(new FolderId(203), "寄件備份", FolderRole.Sent, false),
                new(new FolderId(204), "所有郵件", FolderRole.Archive, false),
                new(new FolderId(205), "垃圾郵件", FolderRole.Junk, false),
                new(new FolderId(206), "垃圾桶", FolderRole.Trash, false),
                new(new FolderId(207), "家庭", FolderRole.General, true),
                new(new FolderId(208), "旅行", FolderRole.General, true),
                new(new FolderId(209), "2027 京都", FolderRole.General, true, new FolderId(208)),
                new(new FolderId(210), "收據", FolderRole.General, true),
                new(new FolderId(211), "電子報", FolderRole.General, true),
            ]),
            new SampleAccount(side, new EmailAddress("Rain Lin", side.Address),
            [
                new(new FolderId(301), "Inbox", FolderRole.Inbox, false),
                new(new FolderId(302), "Drafts", FolderRole.Drafts, false),
                new(new FolderId(303), "Sent", FolderRole.Sent, false),
                new(new FolderId(304), "Archive", FolderRole.Archive, false),
                new(new FolderId(305), "Spam", FolderRole.Junk, false),
                new(new FolderId(306), "Trash", FolderRole.Trash, false),
            ]),
        ];
    }

    // 每一種郵件列的狀態都至少有一個固定的討論串，不依賴亂數是否剛好產生
    private IEnumerable<Plan> ShowcasePlans()
    {
        IReadOnlyList<SamplePerson> zh = SampleContent.ChinesePeople;
        IReadOnlyList<SamplePerson> en = SampleContent.EnglishPeople;
        IReadOnlyList<SampleTopic> zhTopics = SampleContent.ChineseTopics;
        IReadOnlyList<SampleTopic> enTopics = SampleContent.EnglishTopics;

        yield return new Plan(0, zhTopics[1], At(0), [zh[0], zh[1], zh[2], zh[3]])
        {
            MessageCount = 5,
            Unread = true,
            Starred = true,
            Attachments = true,
            Folders = [new(101), new(108)],
        };

        // HTML 的範例：內嵌圖片、被阻擋的遠端圖片、追蹤像素、末端引文與附件
        yield return new Plan(0, SampleContent.DesignReviewHtml, At(0), [zh[11]])
        {
            MessageCount = 2,
            RepliesFromSelf = true,
            Unread = true,
            Attachments = true,
            HtmlBody = SampleContent.DesignReviewHtmlBody,
            InlinePictures = true,
            Folders = [new(101), new(108)],
        };

        // 整封都是排版表格與遠端圖片的電子報，而且回覆至是另一個網域（可疑郵件的第一項檢查）
        yield return new Plan(1, SampleContent.NewsletterHtml, At(2), [SampleContent.EnglishPeople[4]])
        {
            HtmlBody = SampleContent.NewsletterHtmlBody,
            ReplyTo = new EmailAddress(null, "reply@mailer.example.net"),
            Folders = [new(201), new(204), new(211)],
        };
        yield return new Plan(
            0,
            new SampleTopic(
                "【重要】2027 年度全公司資訊安全稽核前置作業：請各部門於 12 月 31 日前完成帳號權限盤點、外部共用連結清理與裝置加密狀態回報（含填寫說明與常見問題）",
                "各位同仁好，為配合明年度的資訊安全稽核，請各部門依附件的說明完成三項前置作業。\n逾期未完成的部門將列入稽核追蹤項目。",
                "資安稽核前置作業說明.pdf"),
            At(0),
            [SampleContent.LongNamePerson])
        {
            Unread = true,
            Attachments = true,
            Folders = [new(101)],
        };
        yield return new Plan(1, zhTopics[12], At(0), [zh[2], zh[10]])
        {
            MessageCount = 3,
            RepliesFromSelf = true,
            Draft = true,
            Folders = [new(201), new(202), new(204), new(207)],
        };
        yield return new Plan(1, enTopics[6], At(0), [SampleContent.AddressOnlyPerson])
        {
            Unread = true,
            Folders = [new(201), new(204), new(210)],
        };
        yield return new Plan(0, zhTopics[20], At(1), [zh[8]])
        {
            MessageCount = 2,
            RepliesFromSelf = true,
            PendingSync = true,
            Folders = [new(101)],
        };
        yield return new Plan(2, enTopics[1], At(1), [en[6]])
        {
            NeedsAttention = true,
            Attachments = true,
            Folders = [new(301)],
        };
        yield return new Plan(0, zhTopics[8], At(1), [zh[4], zh[5]])
        {
            SelfOnly = true,
            Folders = [new(103)],
        };
        yield return new Plan(1, new SampleTopic(string.Empty, "週末要不要一起去看展？聽說新的特展很值得看。"), At(2), [zh[10]])
        {
            NoSubject = true,
            Unread = true,
            Folders = [new(201), new(204)],
        };
        yield return new Plan(0, zhTopics[17], At(3), [zh[9]])
        {
            HeadersOnly = true,
            Attachments = true,
            Folders = [new(101)],
        };
        yield return new Plan(
            0,
            new SampleTopic("🎉 年終聚餐投票 🍲", "請在週五前回覆想去的餐廳，目前有三個選項：火鍋、熱炒、日式定食。\n得票最高的我會先訂位 😋"),
            At(4),
            [zh[5], zh[6], zh[7], zh[3], zh[0]])
        {
            MessageCount = 6,
            Unread = true,
            Folders = [new(101)],
        };
        yield return new Plan(2, enTopics[5], At(5), [en[1], zh[4]])
        {
            MessageCount = 4,
            RepliesFromSelf = true,
            Starred = true,
            Folders = [new(301)],
        };
        yield return new Plan(2, enTopics[10], At(6), [en[0], en[2], en[3]])
        {
            MessageCount = 3,
            Unread = true,
            Attachments = true,
            Folders = [new(301)],
        };
        yield return new Plan(0, zhTopics[24], At(8), [zh[1]])
        {
            SelfOnly = true,
            Draft = true,
            Folders = [new(102)],
        };
    }

    private static IEnumerable<int> RandomDayOffsets()
    {
        // 今天較多；最近三週每天都有，日期群組不論「現在」是星期幾都有內容
        for (int i = 0; i < 6; i++)
        {
            yield return 0;
        }

        for (int day = 1; day <= 20; day++)
        {
            for (int i = 0; i < 3; i++)
            {
                yield return day;
            }
        }

        for (int day = 21; day <= 60; day++)
        {
            yield return day;
        }

        // 較早的討論串在 61 到 420 天前平均分佈，跨越去年，展示「年月日」的時間格式
        for (int i = 0; i < 75; i++)
        {
            yield return 61 + (i * 359 / 75);
        }
    }

    private Plan RandomPlan(int daysAgo)
    {
        double accountRoll = _random.NextDouble();
        int account = accountRoll < 0.55 ? 0 : accountRoll < 0.85 ? 1 : 2;
        bool english = _random.NextDouble() < (account == 2 ? 0.75 : 0.15);
        IReadOnlyList<SampleTopic> topics = english ? SampleContent.EnglishTopics : SampleContent.ChineseTopics;
        IReadOnlyList<SamplePerson> people = english ? SampleContent.EnglishPeople : SampleContent.ChinesePeople;
        SampleTopic topic = topics[_random.Next(topics.Count)];

        double othersRoll = _random.NextDouble();
        int othersCount = othersRoll < 0.7 ? 1 : othersRoll < 0.9 ? 2 : 3;
        var others = people.OrderBy(_ => _random.Next()).Take(othersCount).ToList();

        double sizeRoll = _random.NextDouble();
        int messageCount = sizeRoll < 0.6 ? 1 : sizeRoll < 0.9 ? _random.Next(2, 4) : _random.Next(4, 10);

        var plan = new Plan(account, topic, At(daysAgo), others)
        {
            MessageCount = messageCount,
            RepliesFromSelf = messageCount > 1 && _random.NextDouble() < 0.5,
            SelfOnly = _random.NextDouble() < 0.07,
            Unread = _random.NextDouble() < 0.3,
            Starred = _random.NextDouble() < 0.12,
            Attachments = topic.Attachment is not null && _random.NextDouble() < 0.6,
            Draft = _random.NextDouble() < 0.04,
            PendingSync = _random.NextDouble() < 0.03,
            NeedsAttention = _random.NextDouble() < 0.015,
            NoSubject = _random.NextDouble() < 0.015,
            HeadersOnly = _random.NextDouble() < 0.05,
        };
        plan.Folders = ChooseFolders(plan);
        return plan;
    }

    private List<FolderId> ChooseFolders(Plan plan)
    {
        double roll = _random.NextDouble();
        var folders = new List<FolderId>();
        switch (plan.Account)
        {
            case 0:
                folders.Add(plan.SelfOnly ? new(103)
                    : roll < 0.62 ? new(101)
                    : roll < 0.76 ? new(104)
                    : roll < 0.88 ? new(108 + _random.Next(3))
                    : roll < 0.92 ? new(112)
                    : roll < 0.96 ? new(105)
                    : new(106));
                break;
            case 1:
                if (plan.SelfOnly)
                {
                    folders.AddRange([new(203), new(204)]);
                }
                else if (roll < 0.05)
                {
                    folders.Add(new(205));
                }
                else if (roll < 0.08)
                {
                    folders.Add(new(206));
                }
                else
                {
                    folders.Add(new(204));
                    if (_random.NextDouble() < 0.6)
                    {
                        folders.Add(new(201));
                    }

                    if (_random.NextDouble() < 0.4)
                    {
                        folders.Add(new(207 + _random.Next(5)));
                    }
                }

                break;
            default:
                folders.Add(plan.SelfOnly ? new(303)
                    : roll < 0.7 ? new(301)
                    : roll < 0.9 ? new(304)
                    : roll < 0.95 ? new(305)
                    : new(306));
                break;
        }

        if (plan.Draft)
        {
            folders.Add(new FolderId(((plan.Account + 1) * 100) + 2));
        }

        return folders;
    }

    private DateTimeOffset At(int daysAgo)
    {
        // 今天的討論串不晚於「現在」；其他日子落在早上七點到晚上十一點之間
        int minute = daysAgo == 0
            ? _random.Next(0, (int)_localNow.TimeOfDay.TotalMinutes + 1)
            : _random.Next(7 * 60, 23 * 60);
        DateTime local = _localNow.Date.AddDays(-daysAgo).AddMinutes(minute);
        return new DateTimeOffset(local, _zone.GetUtcOffset(local));
    }

    private SampleThread Build(Plan plan)
    {
        SampleAccount account = _accounts[plan.Account];
        var self = new SamplePerson(account.Self.DisplayName, account.Self.Address);
        bool english = SampleContent.EnglishTopics.Contains(plan.Topic);
        int count = plan.MessageCount;

        var senders = new SamplePerson[count];
        for (int k = 0; k < count; k++)
        {
            bool draft = plan.Draft && k == count - 1;
            senders[k] = draft || plan.SelfOnly || (plan.RepliesFromSelf && k % 2 == 1)
                ? self
                : plan.Others[k % plan.Others.Count];
        }

        int lastFromOthers = Array.FindLastIndex(senders, sender => sender != self);
        var dates = new DateTimeOffset[count];
        dates[count - 1] = plan.Last;
        for (int k = count - 2; k >= 0; k--)
        {
            dates[k] = dates[k + 1].AddMinutes(-_random.Next(17, 381));
        }

        (bool hasJunk, bool onlyDiscarded, IReadOnlyList<string> locations) = Placement(account, plan.Folders!);

        var messages = new List<ThreadMessage>(count);
        var bodies = new Dictionary<MessageId, MessageBody>();
        var parts = new Dictionary<MessageId, SampleMessageContent>();
        string lastText = plan.Topic.Body;
        for (int k = 0; k < count; k++)
        {
            SamplePerson from = senders[k];
            bool fromSelf = from == self;
            bool draft = plan.Draft && k == count - 1;
            IReadOnlyList<EmailAddress> to = fromSelf ? [.. plan.Others.Take(2).Select(Address)] : [Address(self)];
            IReadOnlyList<EmailAddress> cc = fromSelf
                ? [.. plan.Others.Skip(2).Select(Address)]
                : [.. plan.Others.Where(other => other != from).Select(Address)];
            string text = k == 0 ? plan.Topic.Body
                : draft ? (english ? SampleContent.EnglishDraft : SampleContent.ChineseDraft)
                : Pick(english ? SampleContent.EnglishReplies : SampleContent.ChineseReplies);
            if (!draft)
            {
                lastText = text;
            }

            // HTML 的範例只用在討論串的第一封郵件；之後的回覆照常是純文字
            string? html = k == 0 ? plan.HtmlBody : null;
            var id = new MessageId(_nextMessage++);
            IReadOnlyList<AttachmentInfo> attachments = plan.Attachments && k == 0 ? [Attachment(plan.Topic, html is not null)] : [];
            messages.Add(new ThreadMessage(
                id,
                Address(from),
                to,
                cc,
                dates[k],
                plan.Unread && k == lastFromOthers,
                draft,
                attachments,
                plan.HeadersOnly ? BodyAvailability.HeadersOnly : BodyAvailability.Available)
            {
                MessageIdHeader = HeaderId(id),
                InReplyTo = k == 0 ? null : HeaderId(new MessageId(id.Value - 1)),
                Snippet = plan.HeadersOnly ? string.Empty : Snippet(text),
                ReplyTo = plan.ReplyTo is { } replyTo && k == 0 ? [replyTo] : [],
                Bcc = fromSelf && draft ? [Address(self)] : [],
                HasJunkPlacement = hasJunk,
                OnlyInJunkOrTrash = onlyDiscarded,
                Locations = locations,
            });
            if (!plan.HeadersOnly)
            {
                string body = html ?? $"{text}\n\n{from.Name ?? from.Address}";
                bodies[id] = new MessageBody(id, body, html is null ? MessageBodyFormat.PlainText : MessageBodyFormat.Html);
            }

            parts[id] = Content(plan, html, attachments, $"{text}\n\n{from.Name ?? from.Address}");
        }

        var summary = new ThreadSummary(
            new ThreadId(_nextThread++),
            account.Account.Id,
            [.. messages.Select(m => m.From).Where(a => a.Address != self.Address).Distinct()],
            [.. messages.Where(m => m.From.Address == self.Address).SelectMany(m => m.To.Concat(m.Cc)).Where(a => a.Address != self.Address).Distinct()],
            plan.NoSubject ? string.Empty : plan.Topic.Subject,
            plan.HeadersOnly ? null : Snippet(lastText),
            plan.Last,
            count,
            messages.Any(m => m.IsUnread),
            plan.Starred,
            messages.Any(m => m.Attachments.Count > 0),
            plan.Draft,
            plan.PendingSync,
            plan.NeedsAttention);
        return new SampleThread(summary, plan.Folders!.ToHashSet(), messages, bodies, parts);
    }

    /// <summary>討論串所在的集合：是否有副本在垃圾郵件、是否全部都在垃圾郵件或垃圾桶，以及顯示用的名稱。</summary>
    private static (bool HasJunk, bool OnlyDiscarded, IReadOnlyList<string> Names) Placement(SampleAccount account, IReadOnlyList<FolderId> folders)
    {
        List<SampleFolder> placed = [.. folders.Select(id => account.Folders.First(folder => folder.Id == id))];
        return (
            placed.Any(folder => folder.Role == FolderRole.Junk),
            placed.Count > 0 && placed.All(folder => folder.Role is FolderRole.Junk or FolderRole.Trash),
            [.. placed.Select(folder => folder.Name)]);
    }

    /// <summary>一封郵件的 MIME 部分：內文一段，HTML 的範例另外帶兩張已下載的內嵌圖片。</summary>
    private static SampleMessageContent Content(Plan plan, string? html, IReadOnlyList<AttachmentInfo> attachments, string plainText)
    {
        SamplePart body = html is null
            ? new SamplePart("1", "text/plain", null, Text(plainText))
            : new SamplePart("1", "text/html", null, Text(html));
        IReadOnlyList<SamplePart> inline = html is null || !plan.InlinePictures
            ? []
            :
            [
                new SamplePart("2", "image/png", "<diagram@studio.example.com>", SampleContent.DiagramPicture),
                new SamplePart("3", "image/png", "<logo@studio.example.com>", SampleContent.LogoPicture),
            ];
        return new SampleMessageContent(
            plan.HeadersOnly ? BodyReadState.NotDownloaded : BodyReadState.Available,
            [body],
            inline,
            [.. attachments.Select(attachment => new SamplePart(attachment.Section, attachment.ContentType, null, default))]);
    }

    private string Pick(IReadOnlyList<string> values) => values[_random.Next(values.Count)];

    /// <summary>附件的中繼資料；內嵌圖片占用 2 與 3 兩個部分編號時，附件從 4 開始。</summary>
    private AttachmentInfo Attachment(SampleTopic topic, bool afterInlinePictures)
    {
        string name = topic.Attachment ?? "attachment.pdf";
        string type = Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".md" => "text/markdown",
            _ => "application/octet-stream",
        };
        return new AttachmentInfo(name, _random.Next(20_000, 4_000_000), type) { Section = afterInlinePictures ? "4" : "2" };
    }

    private static EmailAddress Address(SamplePerson person) => new(person.Name, person.Address);

    private static string Snippet(string text)
    {
        string flat = string.Join(' ', text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return flat.Length <= 120 ? flat : string.Create(CultureInfo.InvariantCulture, $"{flat[..119]}…");
    }

    /// <summary>一個討論串的產生條件。</summary>
    private sealed class Plan(int account, SampleTopic topic, DateTimeOffset last, IReadOnlyList<SamplePerson> others)
    {
        public int Account { get; } = account;

        public SampleTopic Topic { get; } = topic;

        public DateTimeOffset Last { get; } = last;

        public IReadOnlyList<SamplePerson> Others { get; } = others;

        public int MessageCount { get; init; } = 1;

        public bool RepliesFromSelf { get; init; }

        public bool SelfOnly { get; init; }

        public bool Unread { get; init; }

        public bool Starred { get; init; }

        public bool Attachments { get; init; }

        public bool Draft { get; init; }

        public bool PendingSync { get; init; }

        public bool NeedsAttention { get; init; }

        public bool NoSubject { get; init; }

        public bool HeadersOnly { get; init; }

        /// <summary>第一封郵件改以這段 HTML 作為內文；沒有時整個討論串都是純文字。</summary>
        public string? HtmlBody { get; init; }

        /// <summary>HTML 的內文以 <c>cid:</c> 參照兩張已下載的內嵌圖片。</summary>
        public bool InlinePictures { get; init; }

        /// <summary>第一封郵件的回覆至；用來展示可疑郵件的檢查。</summary>
        public EmailAddress? ReplyTo { get; init; }

        public IReadOnlyList<FolderId>? Folders { get; set; }
    }
}
