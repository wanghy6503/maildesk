using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Reading;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Reading;

/// <summary>
/// 可以手動前進的時間來源，計時器由 <see cref="Advance"/> 觸發：閱讀區把變更通知延遲之後才重新讀取，
/// 測試不必等真實時間經過。
/// </summary>
internal sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
{
    private readonly List<FakeTimer> _timers = [];

    public DateTimeOffset Now { get; private set; } = now;

    public override TimeZoneInfo LocalTimeZone => FixedTimeProvider.Taipei;

    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(callback, state, this);
        _timers.Add(timer);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>前進時間，並觸發已經到期的計時器。</summary>
    public void Advance(TimeSpan by)
    {
        Now += by;
        foreach (FakeTimer timer in _timers.ToList())
        {
            timer.FireIfDue(Now);
        }
    }

    private sealed class FakeTimer(TimerCallback callback, object? state, ManualTimeProvider owner) : ITimer
    {
        private DateTimeOffset? _due;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _due = dueTime == Timeout.InfiniteTimeSpan ? null : owner.Now + dueTime;
            return true;
        }

        public void FireIfDue(DateTimeOffset now)
        {
            if (_due is { } due && now >= due)
            {
                _due = null;
                callback(state);
            }
        }

        public void Dispose()
        {
            _due = null;
            owner._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>只需要「有一個閱讀區」的測試（例如命令綁定）用的最小組裝。</summary>
internal static class ReadingTesting
{
    /// <summary>以全新的假物件建立一個閱讀區與它的清單；呼叫端負責處置它們。</summary>
    public static (ThreadListViewModel List, ReadingViewModel Reading) Create(WorkspaceContext workspace)
    {
        var directory = new FakeDirectory();
        var time = new FixedTimeProvider(FixedTimeProvider.Thursday);
        var context = new InlineSynchronizationContext();
        var list = new ThreadListViewModel(workspace, new FakeThreadSource(), directory, Mail.NoSync(), time, context);
        var reading = new ReadingViewModel(
            workspace,
            list,
            new FakeThreadReader(),
            directory,
            new FakeBodySource(),
            new FakeRenderer(),
            new FakeWatcher(),
            new FakeRemoteContent(),
            new ConfirmationService(new RecordingConfirmationPresenter()),
            new FakeAttachmentFiles(),
            time,
            context);
        return (list, reading);
    }
}

/// <summary>由測試控制的內文來源。</summary>
internal sealed class FakeBodySource : IMessageBodySource
{
    public Dictionary<MessageId, BodyReadResult> Results { get; } = [];

    public List<MessageId> Reads { get; } = [];

    public ValueTask<BodyReadResult> ReadBodiesAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        Reads.Add(message);
        return ValueTask.FromResult(Results.TryGetValue(message, out BodyReadResult? result)
            ? result
            : new BodyReadResult(BodyReadState.NotFound, [], []));
    }

    public void Available(long message, string text = "內文", IReadOnlyList<InlinePartInfo>? inline = null) =>
        Results[new MessageId(message)] = new BodyReadResult(
            BodyReadState.Available,
            [new BodyText("1", BodyTextFormat.PlainText, text)],
            inline ?? []);

    public void State(long message, BodyReadState state) =>
        Results[new MessageId(message)] = new BodyReadResult(state, [], []);
}

/// <summary>由測試控制的內容管線：記下每次請求，傳回測試指定的結果。</summary>
internal sealed class FakeRenderer : IMessageRenderer
{
    public List<MessageRenderRequest> Requests { get; } = [];

    /// <summary>依郵件決定結果；沒有指定時是一段普通的框架內容。</summary>
    public Func<MessageRenderRequest, RenderedMessage> Render { get; set; } = request =>
        new RenderedMessage(request.Message)
        {
            FrameContent = "<p>" + string.Concat(request.Bodies.Select(body => body.Text)) + "</p>",
            FrameCsp = "default-src 'none'",
        };

    public Task<RenderedMessage> RenderAsync(MessageRenderRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        return Task.FromResult(Render(request));
    }
}

/// <summary>由測試觸發的討論串變化通知。</summary>
internal sealed class FakeWatcher : IThreadContentWatcher
{
    private readonly List<(ThreadId Thread, Action Changed)> _watchers = [];

    public int WatchCount => _watchers.Count;

    public IDisposable Watch(ThreadId thread, Action changed)
    {
        var entry = (thread, changed);
        _watchers.Add(entry);
        return new Stop(() => _watchers.Remove(entry));
    }

    public void Notify(ThreadId thread)
    {
        foreach ((ThreadId watched, Action changed) in _watchers.ToList())
        {
            if (watched == thread)
            {
                changed();
            }
        }
    }

    private sealed class Stop(Action stop) : IDisposable
    {
        public void Dispose() => stop();
    }
}

/// <summary>記憶體中的放行清單。</summary>
internal sealed class FakeRemoteContent : IRemoteContentAllowList
{
    public HashSet<string> Allowed { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Allows(string? senderAddress) => senderAddress is not null && Allowed.Contains(senderAddress);

    public void Allow(string senderAddress) => Allowed.Add(senderAddress);
}

/// <summary>由測試控制的內容下載。</summary>
internal sealed class FakeContentService : IMessageContentService
{
    public ContentOutcome BodyOutcome { get; set; } = ContentOutcome.Completed;

    public ContentOutcome PartOutcome { get; set; } = ContentOutcome.Completed;

    /// <summary>下載一個部分時寫入的內容。</summary>
    public byte[] PartContent { get; set; } = [1, 2, 3, 4];

    /// <summary>下載一個部分時回報的進度。</summary>
    public IReadOnlyList<ContentDownloadProgress> PartProgress { get; set; } = [];

    public List<BodyRequest> BodyRequests { get; } = [];

    public List<(MessageId Message, string Section)> PartRequests { get; } = [];

    /// <summary>設定後，下載一個部分時取消而不是完成。</summary>
    public bool CancelPart { get; set; }

    public Task<IReadOnlyList<MessageContentResult>> RequestBodiesAsync(BodyRequest request, CancellationToken cancellationToken = default)
    {
        BodyRequests.Add(request);
        IReadOnlyList<MessageContentResult> results =
        [
            .. request.Messages.Select(message => new MessageContentResult(message, BodyOutcome)),
        ];
        return Task.FromResult(results);
    }

    public async Task<ContentOutcome> DownloadPartAsync(
        MessageId message,
        string section,
        Stream destination,
        IProgress<ContentDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        PartRequests.Add((message, section));
        foreach (ContentDownloadProgress step in PartProgress)
        {
            progress?.Report(step);
        }

        if (CancelPart)
        {
            throw new OperationCanceledException();
        }

        await destination.WriteAsync(PartContent, cancellationToken);
        return PartOutcome;
    }

    public Task<RawExportResult> ExportRawAsync(
        MessageId message,
        Stream destination,
        IProgress<ContentDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new RawExportResult(ContentOutcome.Completed, []));
}

/// <summary>記憶體中的附件檔案：記下每次寫入的資料夾、檔名與內容。</summary>
internal sealed class FakeAttachmentFiles : IAttachmentFiles
{
    public string? SaveFile { get; set; }

    public string? SaveFolder { get; set; }

    public List<(string Folder, string Name, byte[] Content)> Written { get; } = [];

    public List<string> Opened { get; } = [];

    public int OpenFoldersCreated { get; private set; }

    public string? ChooseSaveFile(string suggestedName)
    {
        SuggestedNames.Add(suggestedName);
        return SaveFile;
    }

    public List<string> SuggestedNames { get; } = [];

    public string? ChooseSaveFolder() => SaveFolder;

    public string CreateOpenFolder()
    {
        OpenFoldersCreated++;
        return "open";
    }

    public async Task<string> WriteAsync(string folder, string fileName, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await write(buffer, cancellationToken);
        Written.Add((folder, fileName, buffer.ToArray()));
        return folder + "/" + fileName;
    }

    public async Task WriteToAsync(string path, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await write(buffer, cancellationToken);
        Written.Add((string.Empty, path, buffer.ToArray()));
    }

    public bool Open(string path)
    {
        Opened.Add(path);
        return true;
    }
}
