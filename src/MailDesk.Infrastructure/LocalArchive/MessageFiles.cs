using MailDesk.Core.Conversion;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Reading;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.LocalArchive;

/// <summary>
/// 電腦上的郵件檔：以 <see cref="MessageFileReader"/> 讀入、以 <see cref="MessageFileParser"/> 解析（與匯入相同），
/// 建立只在記憶體中的郵件模型；內容管線是同一個 <see cref="MessageRenderer"/>，只是部分的內容取自檔案本身。
/// 日誌只記錄結果的種類，不記錄檔名、路徑與內容。
/// </summary>
public sealed partial class MessageFiles : IMessageFiles
{
    private static long _sequence;

    private readonly BodyTextDecoder _decoder;
    private readonly IRemoteImageFetcher _fetcher;
    private readonly IChineseConverter? _converter;
    private readonly IDisplayConversion? _display;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggers;
    private readonly ILogger<MessageFiles> _logger;

    /// <param name="decoder">內文的字元集解碼（與閱讀區相同）。</param>
    /// <param name="fetcher">使用者放行遠端內容時的代取（與閱讀區相同）。</param>
    /// <param name="timeProvider">郵件沒有 Date 標頭時，以開啟的時間作為郵件的時間。</param>
    /// <param name="loggers">日誌。</param>
    /// <param name="converter">台灣繁體顯示的轉換引擎；沒有時不轉換。</param>
    /// <param name="display">台灣繁體顯示的設定；沒有時不轉換。</param>
    public MessageFiles(
        BodyTextDecoder decoder,
        IRemoteImageFetcher fetcher,
        TimeProvider timeProvider,
        ILoggerFactory loggers,
        IChineseConverter? converter = null,
        IDisplayConversion? display = null)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(fetcher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggers);
        _decoder = decoder;
        _fetcher = fetcher;
        _time = timeProvider;
        _loggers = loggers;
        _converter = converter;
        _display = display;
        _logger = loggers.CreateLogger<MessageFiles>();
    }

    /// <inheritdoc />
    public async Task<MessageFileResult> OpenAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        MessageFileRead read = await MessageFileReader.ReadAsync(path, cancellationToken).ConfigureAwait(false);
        MessageFileProblem? problem = read.Outcome switch
        {
            MessageFileReadOutcome.Read => null,
            MessageFileReadOutcome.NotFound => MessageFileProblem.NotFound,
            MessageFileReadOutcome.TooLarge => MessageFileProblem.TooLarge,
            _ => MessageFileProblem.Unreadable,
        };
        if (problem is null && MessageFileParser.Parse(read.Content) is { } parsed)
        {
            Opened(_logger, parsed.Message.Parts.Count, parsed.Problems.Count);
            return new MessageFileResult(Build(Path.GetFileName(path), parsed), null);
        }

        problem ??= MessageFileProblem.NotMail;
        NotOpened(_logger, problem.Value);
        return new MessageFileResult(null, problem);
    }

    /// <inheritdoc />
    public MessageFileRendering RenderingFor(MessageFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var renderer = new MessageRenderer(new FilePartContent(file), _fetcher, _loggers.CreateLogger<MessageRenderer>(), _converter, _display);
        return new MessageFileRendering(renderer, renderer);
    }

    /// <summary>暫時的郵件模型：識別碼是負數，帳號是不存在的 0，所有部分都已在本機。</summary>
    private MessageFile Build(string name, ParsedMessageFile parsed)
    {
        long id = -Interlocked.Increment(ref _sequence);
        var message = new MessageId(id);
        IncomingMessage incoming = parsed.Message;
        List<MessagePart> parts = [.. incoming.Parts.OrderBy(part => part.Section, StringComparer.Ordinal)];

        var bodies = new List<BodyText>();
        var decoded = new List<DecodedBodyPart>();
        foreach (MessagePart part in parts.Where(part => part.Role == PartRole.Body))
        {
            if (!parsed.Contents.TryGetValue(part.Section, out byte[]? content))
            {
                continue;
            }

            string text = _decoder.Decode(content, part.Charset, message, part.Section).Text;
            bool html = string.Equals(MediaType(part.ContentType), "text/html", StringComparison.OrdinalIgnoreCase);
            bodies.Add(new BodyText(part.Section, html ? BodyTextFormat.Html : BodyTextFormat.PlainText, text));
            decoded.Add(new DecodedBodyPart(part.ContentType, text));
        }

        IReadOnlyList<InlinePartInfo> inline =
        [
            .. parts
                .Where(part => part.Role == PartRole.Inline)
                .Select(part => new InlinePartInfo(part.Section, part.ContentId, MediaType(part.ContentType), Length(parsed, part), true)),
        ];
        IReadOnlyList<AttachmentInfo> attachments =
        [
            .. parts
                .Where(part => part.Role == PartRole.Attachment)
                .Select(part => new AttachmentInfo(part.FileName ?? string.Empty, Length(parsed, part) ?? 0, MediaType(part.ContentType))
                {
                    Section = part.Section,
                    IsDownloaded = true,
                    IsMessage = MediaType(part.ContentType) is "message/rfc822" or "message/global",
                    Charset = part.Charset,
                }),
        ];

        MessageAddresses addresses = incoming.Addresses;
        var thread = new Core.Mailbox.ThreadMessage(
            message,
            addresses.From.Count > 0 ? addresses.From[0] : new EmailAddress(null, string.Empty),
            addresses.To,
            addresses.Cc,
            incoming.Date ?? incoming.ReceivedAt ?? _time.GetUtcNow(),
            IsUnread: false,
            IsDraft: false,
            attachments,
            BodyAvailability.Available)
        {
            ReplyTo = addresses.ReplyTo,
            MessageIdHeader = Bracketed(incoming.MessageIdHeader),
            InReplyTo = Bracketed(incoming.InReplyTo.Count > 0 ? incoming.InReplyTo[^1] : null),
            Snippet = MessageSnippet.FromBody(decoded),
            ListUnsubscribe = incoming.ListUnsubscribe,
            ListUnsubscribePost = incoming.ListUnsubscribePost,
        };

        return new MessageFile
        {
            Name = name,
            Raw = parsed.Raw,
            Thread = new ThreadContent(new ThreadId(id), new AccountId(0), incoming.Subject, [thread]),
            Bodies = bodies,
            InlineParts = inline,
            Parts = parsed.Contents.ToDictionary(entry => entry.Key, entry => (ReadOnlyMemory<byte>)entry.Value, StringComparer.Ordinal),
        };
    }

    private static long? Length(ParsedMessageFile parsed, MessagePart part) =>
        parsed.Contents.TryGetValue(part.Section, out byte[]? content) ? content.Length : part.Size;

    private static string? Bracketed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.StartsWith('<') ? value : "<" + value.Trim() + ">";

    private static string MediaType(string contentType) => contentType.Split(';', 2)[0].Trim().ToLowerInvariant();

    [LoggerMessage(Level = LogLevel.Information, Message = "Opened a message file with {Parts} MIME part(s) and {Problems} data problem(s)")]
    private static partial void Opened(ILogger logger, int parts, int problems);

    [LoggerMessage(Level = LogLevel.Information, Message = "A message file was not opened: {Problem}")]
    private static partial void NotOpened(ILogger logger, MessageFileProblem problem);

    /// <summary>內嵌圖片與附件的內容取自檔案本身；其他郵件的部分一律沒有。</summary>
    private sealed class FilePartContent(MessageFile file) : IMessagePartContent
    {
        public ValueTask<OpenedPart?> OpenAsync(MessageId message, string section, CancellationToken cancellationToken = default)
        {
            if (message != file.Message || !file.Parts.TryGetValue(section, out ReadOnlyMemory<byte> content))
            {
                return ValueTask.FromResult<OpenedPart?>(null);
            }

            string contentType = file.InlineParts.FirstOrDefault(part => part.Section == section)?.ContentType
                ?? file.Thread.Messages[0].Attachments.FirstOrDefault(part => part.Section == section)?.ContentType
                ?? "application/octet-stream";
            return ValueTask.FromResult<OpenedPart?>(new OpenedPart(new MemoryStream(content.ToArray(), writable: false), contentType, content.Length));
        }
    }
}
