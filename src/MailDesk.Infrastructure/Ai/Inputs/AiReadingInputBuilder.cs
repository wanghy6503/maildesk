using System.Globalization;
using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Ai.Access;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Inputs;

/// <summary>
/// 閱讀助手的輸入建構：讀取範圍內的郵件、以互動優先級要求下載缺少的內文（最多等 <see cref="DownloadWait"/>）、
/// 取閱讀的文字服務提供的原文純文字（不經台灣繁體顯示的轉換）、去掉或附上引文，並為每封郵件組成標頭與內文。
/// 圍欄由 <see cref="AiInputMessage.Fenced"/> 以共用的圍欄函式產生。
/// </summary>
/// <remarks>
/// <para>整串的範圍不含尚未寄出的草稿，每封只取它自己的新內容；單封的範圍另附它的引文（最多 <see cref="MaxQuoteCharacters"/> 個字元，標示為引文）；
/// 選取文字的範圍送出那封郵件的標頭與選取的文字。翻譯只送內文，不送標頭與引文。</para>
/// <para>每封郵件的標頭：寄件者的名稱與位址、收件者與副本（名稱，最多 <see cref="MaxRecipientNames"/> 位，其餘以人數表示）、
/// 含時區的 ISO 8601 日期（使用者的時區）、主旨、附件檔名。附件本身不送出。</para>
/// </remarks>
public sealed partial class AiReadingInputBuilder
{
    /// <summary>缺少的內文最多等待下載的時間。</summary>
    public static readonly TimeSpan DownloadWait = TimeSpan.FromSeconds(15);

    /// <summary>單封範圍附上的引文最多的字元數。</summary>
    public const int MaxQuoteCharacters = 2000;

    /// <summary>收件者與副本最多列出的名稱數。</summary>
    public const int MaxRecipientNames = 10;

    /// <summary>引文之前的標示行。</summary>
    public const string QuoteLabel = "[Quoted text of earlier emails]";

    /// <summary>引文超過上限而被截斷時，接在引文之後的標示行。</summary>
    public const string QuoteTruncatedLabel = "[The quoted text continues but is not included]";

    private readonly IThreadReader _threads;
    private readonly IMessageBodySource _bodies;
    private readonly IMessageTextSource _text;
    private readonly IMessageContentService? _downloads;
    private readonly TimeProvider _time;
    private readonly ILogger<AiReadingInputBuilder> _logger;

    /// <param name="threads">討論串內容的讀取。</param>
    /// <param name="bodies">內文部分的讀取（不觸發下載）。</param>
    /// <param name="text">閱讀的文字服務；只使用它的原文。</param>
    /// <param name="downloads">內文的按需下載；沒有時（例如範例資料）缺少的內文直接成為缺口。</param>
    /// <param name="time">使用者的時區與下載等待的計時。</param>
    /// <param name="logger">日誌：只記錄識別碼與數量。</param>
    public AiReadingInputBuilder(
        IThreadReader threads,
        IMessageBodySource bodies,
        IMessageTextSource text,
        IMessageContentService? downloads,
        TimeProvider time,
        ILogger<AiReadingInputBuilder> logger)
    {
        ArgumentNullException.ThrowIfNull(threads);
        ArgumentNullException.ThrowIfNull(bodies);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _threads = threads;
        _bodies = bodies;
        _text = text;
        _downloads = downloads;
        _time = time;
        _logger = logger;
    }

    /// <summary>讀取範圍並建構每封郵件的資料。</summary>
    /// <param name="scope">範圍。</param>
    /// <param name="textOnly">只送內文（翻譯）：沒有標頭，也不附引文。</param>
    /// <param name="download">缺少內文時要求下載並等待；為否時（查詢快取）直接成為缺口。</param>
    /// <param name="cancellationToken">取消。</param>
    /// <exception cref="AiReadingException">討論串或郵件不存在，或沒有任何一封有內文。</exception>
    public async Task<AiReadingInput> BuildAsync(AiReadingScope scope, bool textOnly, bool download, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ThreadContent thread = await _threads.GetThreadAsync(scope.Thread, cancellationToken).ConfigureAwait(false) is { Messages.Count: > 0 } found
            ? found
            : throw new AiReadingException(AiReadingProblem.SourceNotFound);
        List<MessageId> threadMessages = [.. thread.Messages.Where(m => !m.IsDraft).Select(m => m.Id)];
        List<ThreadMessage> targets = scope.Kind == AiReadingScopeKind.Thread
            ? [.. thread.Messages.Where(m => !m.IsDraft)]
            : thread.Messages.FirstOrDefault(m => m.Id == scope.Message) is { } single
                ? [single]
                : throw new AiReadingException(AiReadingProblem.SourceNotFound);
        if (targets.Count == 0)
        {
            throw new AiReadingException(AiReadingProblem.NoContent);
        }

        if (scope.Kind == AiReadingScopeKind.Selection)
        {
            AiInputMessage selection = Create(thread, targets[0], "m1", AiDataFence.Selection, textOnly, scope.SelectedText!.ReplaceLineEndings("\n").Trim());
            return new AiReadingInput(scope, thread.Account, [selection], [], threadMessages);
        }

        var texts = new Dictionary<MessageId, string>();
        var missing = new List<ThreadMessage>();
        foreach (ThreadMessage message in targets)
        {
            if (await ReadTextAsync(thread.Account, message, cancellationToken).ConfigureAwait(false) is { } text)
            {
                texts[message.Id] = text;
            }
            else
            {
                missing.Add(message);
            }
        }

        if (missing.Count > 0 && download && _downloads is not null)
        {
            await DownloadAsync([.. missing.Select(m => m.Id)], scope.Message, cancellationToken).ConfigureAwait(false);
            foreach (ThreadMessage message in missing.ToList())
            {
                if (await ReadTextAsync(thread.Account, message, cancellationToken).ConfigureAwait(false) is { } text)
                {
                    texts[message.Id] = text;
                    missing.Remove(message);
                }
            }
        }

        List<MessageId> missingIds = [.. missing.Select(m => m.Id)];
        if (texts.Count == 0)
        {
            throw new AiReadingException(AiReadingProblem.NoContent, missingIds);
        }

        var messages = new List<AiInputMessage>();
        foreach (ThreadMessage message in targets.Where(m => texts.ContainsKey(m.Id)))
        {
            string code = "m" + (messages.Count + 1).ToString(CultureInfo.InvariantCulture);
            messages.Add(Create(thread, message, code, AiDataFence.Email, textOnly, Body(texts[message.Id], scope.Kind, textOnly)));
        }

        if (missingIds.Count > 0)
        {
            BodiesMissing(_logger, scope.Thread.Value, missingIds.Count);
        }

        return new AiReadingInput(scope, thread.Account, messages, missingIds, threadMessages);
    }

    /// <summary>送出的內文：整串與翻譯只取新內容；單封另附標示的引文（最多 <see cref="MaxQuoteCharacters"/> 個字元）。</summary>
    private static string Body(string text, AiReadingScopeKind scope, bool textOnly)
    {
        (string body, string? quote) = AiQuoteSplitter.Split(text);
        if (textOnly || scope != AiReadingScopeKind.Message || quote is null)
        {
            return body;
        }

        (string shown, bool truncated) = MailboxToolOutput.Truncate(quote, MaxQuoteCharacters);
        return body + "\n\n" + QuoteLabel + "\n" + shown.TrimEnd() + (truncated ? "\n" + QuoteTruncatedLabel : string.Empty);
    }

    private AiInputMessage Create(ThreadContent thread, ThreadMessage message, string code, string tag, bool textOnly, string body) => new()
    {
        Code = code,
        Message = message.Id,
        From = message.From,
        Date = TimeZoneInfo.ConvertTime(message.Date, _time.LocalTimeZone),
        Tag = tag,
        Header = textOnly ? string.Empty : Header(thread, message),
        Body = body,
    };

    private string Header(ThreadContent thread, ThreadMessage message)
    {
        var header = new StringBuilder();
        header.Append("From: ").Append(MailboxToolOutput.Address(message.From));
        if (message.To.Count > 0)
        {
            header.Append("\nTo: ").Append(Names(message.To));
        }

        if (message.Cc.Count > 0)
        {
            header.Append("\nCc: ").Append(Names(message.Cc));
        }

        header.Append("\nDate: ").Append(MailboxToolOutput.Date(message.Date, _time.LocalTimeZone));
        header.Append("\nSubject: ").Append(MailboxToolOutput.OneLine(thread.Subject));
        if (message.Attachments.Count > 0)
        {
            header.Append("\nAttachments: ").Append(string.Join("; ", message.Attachments.Select(a => MailboxToolOutput.OneLine(a.FileName))));
        }

        return header.ToString();
    }

    /// <summary>收件者的名稱（沒有名稱時是位址），最多 <see cref="MaxRecipientNames"/> 位，其餘以人數表示。</summary>
    private static string Names(IReadOnlyList<EmailAddress> addresses)
    {
        string shown = string.Join(", ", addresses.Take(MaxRecipientNames).Select(address =>
            MailboxToolOutput.OneLine(address.DisplayName) is { Length: > 0 } name ? name : MailboxToolOutput.OneLine(address.Address)));
        return addresses.Count > MaxRecipientNames
            ? shown + string.Create(CultureInfo.InvariantCulture, $", and {addresses.Count - MaxRecipientNames} more")
            : shown;
    }

    /// <summary>
    /// 內文的原文純文字；內文還沒有下載（或內容檔案遺失、郵件已不存在）時為 <see langword="null"/>。不觸發下載。
    /// 本機的草稿郵件沒有內文部分，文字是空的。
    /// </summary>
    private async Task<string?> ReadTextAsync(AccountId account, ThreadMessage message, CancellationToken cancellationToken)
    {
        BodyReadResult bodies = await _bodies.ReadBodiesAsync(message.Id, cancellationToken).ConfigureAwait(false);
        if (bodies.State != BodyReadState.Available)
        {
            return null;
        }

        var context = new MessageRenderContext(
            account,
            string.IsNullOrEmpty(message.From.Address) ? null : message.From.Address.ToLowerInvariant(),
            message.HasJunkPlacement,
            RemoteContentAllowed: false,
            ShowOriginalColors: false,
            ReaderColorScheme.Light);
        var request = new MessageRenderRequest(message.Id, bodies.Bodies, bodies.InlineParts, context) { PlainTextReading = true };
        MessageText text = await _text.GetTextAsync(request, cancellationToken).ConfigureAwait(false);
        return text.Original;
    }

    /// <summary>以互動優先級要求下載，最多等 <see cref="DownloadWait"/>；逾時不是錯誤，仍然缺少的郵件成為缺口。</summary>
    private async Task DownloadAsync(IReadOnlyList<MessageId> messages, MessageId? displayed, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(DownloadWait, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await _downloads!.RequestBodiesAsync(new BodyRequest(messages, displayed), linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            DownloadTimedOut(_logger, messages.Count);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Waiting for {Count} message bodies to download timed out; they are reported as missing")]
    private static partial void DownloadTimedOut(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI input for thread {Thread}: {Count} message(s) without a body are not sent")]
    private static partial void BodiesMissing(ILogger logger, long thread, int count);
}
