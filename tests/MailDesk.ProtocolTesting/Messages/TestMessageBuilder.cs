using System.Text;
using MailKit;
using MimeKit;
using MimeKit.Text;

namespace MailDesk.ProtocolTesting.Messages;

/// <summary>
/// 產生可重現的測試郵件：同一個種子與同樣的設定，每次產生的 MIME 內容逐位元組相同（包含 multipart 分界字串）。
/// 沒有指定的欄位由種子決定，內容一律是虛構的，地址只用保留網域 example.com、example.org、example.net。
/// </summary>
public sealed class TestMessageBuilder(int seed)
{
    private static readonly DateTimeOffset BaseDate = new(2026, 1, 5, 9, 0, 0, TimeSpan.FromHours(8));

    private static readonly (string Name, string Address)[] EnglishPeople =
    [
        ("Alice Example", "alice@example.com"),
        ("Bob Example", "bob@example.org"),
        ("Carol Example", "carol@example.net"),
        ("Dave Example", "dave@example.com"),
    ];

    private static readonly (string Name, string Address)[] ChinesePeople =
    [
        ("王小明", "xiaoming.wang@example.com"),
        ("李小華", "xiaohua.li@example.org"),
        ("張三", "san.zhang@example.net"),
        ("李四", "si.li@example.com"),
    ];

    private static readonly string[] EnglishSubjects =
        ["Quarterly report draft", "Lunch on Friday", "Project kickoff notes", "Invoice for review", "Travel itinerary"];

    private static readonly string[] ChineseSubjects =
        ["季度報告草稿", "週五午餐聚會", "專案啟動會議紀錄", "請款單待審核", "出差行程確認"];

    private static readonly string[] EnglishSentences =
    [
        "Please check the numbers in the attached sheet before Friday.",
        "The meeting moved to three o'clock; the room is unchanged.",
        "Legal still needs to review this draft.",
        "Thanks for the help, the project is on schedule.",
        "Let me know if anything is missing.",
    ];

    private static readonly string[] ChineseSentences =
    [
        "請在本週五前確認附件中的數字。",
        "會議改到下午三點，地點不變。",
        "這份草稿還需要法務部門審閱。",
        "謝謝大家的協助，專案進度符合預期。",
        "如果有遺漏的地方請告訴我。",
    ];

    private readonly List<MailboxAddress> _to = [];
    private readonly List<MailboxAddress> _cc = [];
    private readonly List<(string FileName, int Size)> _attachments = [];
    private readonly List<string> _references = [];
    private bool _traditionalChinese;
    private string? _subject;
    private MailboxAddress? _from;
    private DateTimeOffset? _date;
    private MessageFlags _flags;
    private string? _textBody;
    private string? _htmlBody;
    private string? _messageId;
    private string? _inReplyTo;

    /// <summary>以種子 <paramref name="firstSeed"/> 起連續產生 <paramref name="count"/> 封預設內容的郵件。</summary>
    public static IReadOnlyList<TestMessage> CreateMany(int count, int firstSeed = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return [.. Enumerable.Range(firstSeed, count).Select(seed => new TestMessageBuilder(seed).Build())];
    }

    /// <summary>未指定的主旨、人名與內文改用台灣繁體中文。</summary>
    public TestMessageBuilder InTraditionalChinese()
    {
        _traditionalChinese = true;
        return this;
    }

    public TestMessageBuilder WithSubject(string subject)
    {
        _subject = subject;
        return this;
    }

    public TestMessageBuilder WithFrom(string name, string address)
    {
        _from = new MailboxAddress(name, address);
        return this;
    }

    /// <summary>加入一位收件者；指定任何收件者後就不再產生預設收件者。</summary>
    public TestMessageBuilder WithTo(string name, string address)
    {
        _to.Add(new MailboxAddress(name, address));
        return this;
    }

    public TestMessageBuilder WithCc(string name, string address)
    {
        _cc.Add(new MailboxAddress(name, address));
        return this;
    }

    /// <summary>Date 標頭，同時也是附加到伺服器時的 INTERNALDATE。</summary>
    public TestMessageBuilder WithDate(DateTimeOffset date)
    {
        _date = date;
        return this;
    }

    /// <summary>附加到伺服器時要帶的旗標。</summary>
    public TestMessageBuilder WithFlags(MessageFlags flags)
    {
        _flags = flags;
        return this;
    }

    public TestMessageBuilder WithTextBody(string text)
    {
        _textBody = text;
        return this;
    }

    /// <summary>加入 HTML 內文；郵件會變成純文字與 HTML 的 multipart/alternative。</summary>
    public TestMessageBuilder WithHtmlBody(string html)
    {
        _htmlBody = html;
        return this;
    }

    /// <summary>加入指定大小的附件，內容是由種子決定的位元組。</summary>
    public TestMessageBuilder WithAttachment(string fileName, int sizeInBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sizeInBytes);
        _attachments.Add((fileName, sizeInBytes));
        return this;
    }

    /// <summary>Message-ID，不含角括號。</summary>
    public TestMessageBuilder WithMessageId(string messageId)
    {
        _messageId = messageId;
        return this;
    }

    /// <summary>In-Reply-To，不含角括號。</summary>
    public TestMessageBuilder WithInReplyTo(string messageId)
    {
        _inReplyTo = messageId;
        return this;
    }

    /// <summary>References 的完整鏈，依序排列，不含角括號。</summary>
    public TestMessageBuilder WithReferences(params string[] messageIds)
    {
        _references.AddRange(messageIds);
        return this;
    }

    public TestMessage Build()
    {
        var random = new SeededRandom(seed);
        (string Name, string Address)[] people = _traditionalChinese ? ChinesePeople : EnglishPeople;
        string[] subjects = _traditionalChinese ? ChineseSubjects : EnglishSubjects;
        string[] sentences = _traditionalChinese ? ChineseSentences : EnglishSentences;

        int sender = random.Next(people.Length);
        int recipient = (sender + 1 + random.Next(people.Length - 1)) % people.Length;
        string defaultSubject = $"{subjects[random.Next(subjects.Length)]} #{seed}";
        string defaultText = string.Join(
            _traditionalChinese ? string.Empty : " ",
            Enumerable.Range(0, 3).Select(_ => sentences[random.Next(sentences.Length)]));
        DateTimeOffset date = _date ?? BaseDate.AddMinutes(seed * 37L);

        var message = new MimeMessage();
        message.From.Add(_from ?? new MailboxAddress(people[sender].Name, people[sender].Address));
        message.To.AddRange(_to.Count > 0 ? _to : [new MailboxAddress(people[recipient].Name, people[recipient].Address)]);
        message.Cc.AddRange(_cc);
        message.Subject = _subject ?? defaultSubject;
        message.Date = date;
        message.MessageId = _messageId ?? $"seed-{seed}@example.com";
        if (_inReplyTo is not null)
        {
            message.InReplyTo = _inReplyTo;
        }

        foreach (string reference in _references)
        {
            message.References.Add(reference);
        }

        int boundary = 0;
        MimeEntity body = Text(TextFormat.Plain, _textBody ?? defaultText);
        if (_htmlBody is not null)
        {
            body = new MultipartAlternative { body, Text(TextFormat.Html, _htmlBody) };
            ((Multipart)body).Boundary = $"=_maildesk_{seed}_{boundary++}";
        }

        if (_attachments.Count > 0)
        {
            var mixed = new Multipart("mixed") { body };
            mixed.Boundary = $"=_maildesk_{seed}_{boundary}";
            foreach ((string fileName, int size) in _attachments)
            {
                byte[] content = new byte[size];
                random.NextBytes(content);
                mixed.Add(new MimePart("application", "octet-stream")
                {
                    Content = new MimeContent(new MemoryStream(content)),
                    ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
                    ContentTransferEncoding = ContentEncoding.Base64,
                    FileName = fileName,
                });
            }

            body = mixed;
        }

        message.Body = body;
        return new TestMessage(message, _flags, date);
    }

    private static TextPart Text(TextFormat format, string text)
    {
        var part = new TextPart(format);
        part.SetText(Encoding.UTF8, text);
        part.ContentTransferEncoding = text.All(char.IsAscii) ? ContentEncoding.SevenBit : ContentEncoding.QuotedPrintable;
        return part;
    }

    /// <summary>SplitMix64：演算法固定，同一個種子在任何執行環境都產生相同的序列。</summary>
    private sealed class SeededRandom(int seed)
    {
        private ulong _state = unchecked((ulong)seed);

        public int Next(int maxExclusive) => (int)(NextUInt64() % (ulong)maxExclusive);

        public void NextBytes(Span<byte> buffer)
        {
            for (int i = 0; i < buffer.Length; i += 8)
            {
                ulong value = NextUInt64();
                for (int j = 0; j < 8 && i + j < buffer.Length; j++)
                {
                    buffer[i + j] = (byte)(value >> (8 * j));
                }
            }
        }

        private ulong NextUInt64()
        {
            ulong z = _state += 0x9E3779B97F4A7C15;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
            return z ^ (z >> 31);
        }
    }
}
