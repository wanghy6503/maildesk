using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Ai.Inputs;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Search;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Ai.Reading;

/// <summary>
/// 一個討論串的假信箱：討論串的讀取、內文的讀取（有內文的郵件才是已下載）、閱讀的文字服務與討論串的監看。
/// 文字服務的原文是內文本身，顯示的文字一律經過 <see cref="Display"/>（模擬台灣繁體顯示的轉換），所以可以檢查送出的是原文。
/// </summary>
internal sealed class FakeMailbox : IThreadReader, IMessageBodySource, IMessageTextSource, IThreadContentWatcher
{
    public static readonly ThreadId Thread = new(7);

    public static readonly AccountId Account = new(3);

    /// <summary>2026-12-15 02:00 UTC，也就是 UTC+8 的星期二 10:00。</summary>
    public static readonly DateTimeOffset Start = new(2026, 12, 15, 2, 0, 0, TimeSpan.Zero);

    public static readonly EmailAddress Alice = new("Alice Chen", "alice@example.com");

    public static readonly EmailAddress Me = new("Bob", "bob@example.org");

    private readonly Lock _gate = new();
    private readonly List<ThreadMessage> _messages = [];
    private readonly Dictionary<MessageId, string> _bodies = [];
    private readonly List<Action> _watchers = [];
    private long _next = 100;

    public string Subject { get; set; } = "Budget review";

    /// <summary>畫面上顯示的文字；送出的內容不得是它。</summary>
    public Func<string, string> Display { get; set; } = text => "[displayed] " + text;

    public int Watchers
    {
        get
        {
            lock (_gate)
            {
                return _watchers.Count;
            }
        }
    }

    /// <summary>加入一封郵件；<paramref name="body"/> 為 <see langword="null"/> 時內文還沒有下載。</summary>
    public MessageId Add(
        string? body,
        int minute = 0,
        EmailAddress? from = null,
        IReadOnlyList<EmailAddress>? to = null,
        IReadOnlyList<EmailAddress>? cc = null,
        bool draft = false,
        IReadOnlyList<AttachmentInfo>? attachments = null)
    {
        lock (_gate)
        {
            var id = new MessageId(++_next);
            _messages.Add(new ThreadMessage(
                id,
                from ?? Alice,
                to ?? [Me],
                cc ?? [],
                Start.AddMinutes(minute),
                IsUnread: false,
                IsDraft: draft,
                attachments ?? [],
                body is null ? BodyAvailability.HeadersOnly : BodyAvailability.Available));
            if (body is not null)
            {
                _bodies[id] = body;
            }

            return id;
        }
    }

    /// <summary>內文下載完成。</summary>
    public void SetBody(MessageId message, string body)
    {
        lock (_gate)
        {
            _bodies[message] = body;
        }
    }

    /// <summary>通知監看者討論串改變了。</summary>
    public void Notify()
    {
        Action[] watchers;
        lock (_gate)
        {
            watchers = [.. _watchers];
        }

        foreach (Action watcher in watchers)
        {
            watcher();
        }
    }

    public ValueTask<ThreadContent?> GetThreadAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(thread == Thread && _messages.Count > 0
                ? new ThreadContent(Thread, Account, Subject, [.. _messages.OrderBy(m => m.Date)])
                : null);
        }
    }

    public ValueTask<MessageBody?> GetBodyAsync(MessageId message, CancellationToken cancellationToken) => ValueTask.FromResult<MessageBody?>(null);

    public ValueTask<BodyReadResult> ReadBodiesAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(
                _bodies.TryGetValue(message, out string? body) ? new BodyReadResult(BodyReadState.Available, [new BodyText("1", BodyTextFormat.PlainText, body)], [])
                : _messages.Any(m => m.Id == message) ? new BodyReadResult(BodyReadState.NotDownloaded, [], [])
                : new BodyReadResult(BodyReadState.NotFound, [], []));
        }
    }

    public Task<MessageText> GetTextAsync(MessageRenderRequest request, CancellationToken cancellationToken = default)
    {
        string original = string.Join("\n\n", request.Bodies.Select(b => b.Text));
        return Task.FromResult(new MessageText(original, Display(original)));
    }

    public IDisposable Watch(ThreadId thread, Action changed)
    {
        lock (_gate)
        {
            _watchers.Add(changed);
        }

        return new Subscription(this, changed);
    }

    private sealed class Subscription(FakeMailbox owner, Action changed) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._watchers.Remove(changed);
            }
        }
    }
}

/// <summary>內文的按需下載：記錄每次請求，以 <see cref="Behavior"/> 決定做什麼（預設什麼都不做就完成）。</summary>
internal sealed class FakeDownloads : IMessageContentService
{
    private readonly List<BodyRequest> _requests = [];

    public Func<BodyRequest, CancellationToken, Task> Behavior { get; set; } = (_, _) => Task.CompletedTask;

    /// <summary>收到請求時完成。</summary>
    public TaskCompletionSource Requested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IReadOnlyList<BodyRequest> Requests
    {
        get
        {
            lock (_requests)
            {
                return [.. _requests];
            }
        }
    }

    public async Task<IReadOnlyList<MessageContentResult>> RequestBodiesAsync(BodyRequest request, CancellationToken cancellationToken = default)
    {
        lock (_requests)
        {
            _requests.Add(request);
        }

        Requested.TrySetResult();
        await Behavior(request, cancellationToken);
        return [.. request.Messages.Select(m => new MessageContentResult(m, ContentOutcome.Completed))];
    }

    public Task<ContentOutcome> DownloadPartAsync(MessageId message, string section, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<RawExportResult> ExportRawAsync(MessageId message, Stream destination, IProgress<ContentDownloadProgress>? progress = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

/// <summary>輸入建構的測試環境：假信箱、假下載與只在測試推進時前進的時間（使用者的時區是 UTC+8）。</summary>
internal sealed class ReadingInputFixture
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("Test/Plus8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");

    public ReadingInputFixture(bool downloads = true)
    {
        Clock = new ManualTimeProvider(FakeMailbox.Start);
        Downloads = downloads ? new FakeDownloads() : null;
        Builder = new AiReadingInputBuilder(Mailbox, Mailbox, Mailbox, Downloads, new ZonedTime(Clock, Zone), NullLogger<AiReadingInputBuilder>.Instance);
    }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public FakeMailbox Mailbox { get; } = new();

    public FakeDownloads? Downloads { get; }

    public ManualTimeProvider Clock { get; }

    public AiReadingInputBuilder Builder { get; }
}
