using MailDesk.Core.Content;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;

namespace MailDesk.Presentation.Reading.Files;

/// <summary>
/// 一個郵件檔在閱讀區的來源：討論串、內文、部分的內容與完整原始內容都取自記憶體中的 <see cref="MessageFile"/>，
/// 所以閱讀區的元件（卡片、附件的另存與開啟、複製文字）照常運作，而不讀寫郵件資料庫、也不連線。
/// 討論串不會改變，變化通知不會發生。其他討論串與郵件一律不存在。所有成員都可以從任何執行緒呼叫。
/// </summary>
public sealed class MessageFileReading : IThreadReader, IMessageBodySource, IThreadContentWatcher, IMessageContentService
{
    /// <param name="file">郵件檔。</param>
    public MessageFileReading(MessageFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        File = file;
    }

    /// <summary>郵件檔。</summary>
    public MessageFile File { get; }

    /// <inheritdoc/>
    public ValueTask<ThreadContent?> GetThreadAsync(ThreadId thread, CancellationToken cancellationToken) =>
        ValueTask.FromResult(thread == File.Thread.Id ? File.Thread : null);

    /// <inheritdoc/>
    public ValueTask<MessageBody?> GetBodyAsync(MessageId message, CancellationToken cancellationToken)
    {
        if (message != File.Message || File.Bodies.Count == 0)
        {
            return ValueTask.FromResult<MessageBody?>(null);
        }

        BodyText body = File.Bodies.FirstOrDefault(candidate => candidate.Format == BodyTextFormat.Html) ?? File.Bodies[0];
        return ValueTask.FromResult<MessageBody?>(new MessageBody(message, body.Text, body.Format == BodyTextFormat.Html ? MessageBodyFormat.Html : MessageBodyFormat.PlainText));
    }

    /// <inheritdoc/>
    public ValueTask<BodyReadResult> ReadBodiesAsync(MessageId message, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(message == File.Message
            ? new BodyReadResult(BodyReadState.Available, File.Bodies, File.InlineParts)
            : new BodyReadResult(BodyReadState.NotFound, [], []));

    /// <inheritdoc/>
    public IDisposable Watch(ThreadId thread, Action changed) => NoChanges.Instance;

    /// <summary>所有部分都已在記憶體中：每封要求的郵件都是已完成（不是這個檔案的郵件是不存在）。</summary>
    public Task<IReadOnlyList<MessageContentResult>> RequestBodiesAsync(BodyRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult<IReadOnlyList<MessageContentResult>>(
            [.. request.Messages.Select(message => new MessageContentResult(message, message == File.Message ? ContentOutcome.Completed : ContentOutcome.NotFound))]);
    }

    /// <inheritdoc/>
    public async Task<ContentOutcome> DownloadPartAsync(
        MessageId message,
        string section,
        Stream destination,
        IProgress<ContentDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (message != File.Message || !File.Parts.TryGetValue(section, out ReadOnlyMemory<byte> content))
        {
            return ContentOutcome.NotFound;
        }

        await destination.WriteAsync(content, cancellationToken).ConfigureAwait(false);
        return ContentOutcome.Completed;
    }

    /// <inheritdoc/>
    public async Task<RawExportResult> ExportRawAsync(
        MessageId message,
        Stream destination,
        IProgress<ContentDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (message != File.Message)
        {
            return new RawExportResult(ContentOutcome.NotFound, []);
        }

        await destination.WriteAsync(File.Raw, cancellationToken).ConfigureAwait(false);
        return new RawExportResult(ContentOutcome.Completed, []);
    }

    private sealed class NoChanges : IDisposable
    {
        public static NoChanges Instance { get; } = new();

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// 郵件檔的遠端內容放行：檔案中的寄件者無法驗證，所以不採用使用者對寄件者的放行（一律不自動顯示遠端內容）；
/// 在這個視窗中放行的寄件者只在這個視窗有效，不寫入設定。可以由多個執行緒同時呼叫。
/// </summary>
public sealed class MessageFileRemoteContent : IRemoteContentAllowList
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _allowed = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public bool Allows(string? senderAddress)
    {
        if (string.IsNullOrWhiteSpace(senderAddress))
        {
            return false;
        }

        lock (_gate)
        {
            return _allowed.Contains(senderAddress.Trim());
        }
    }

    /// <inheritdoc/>
    public void Allow(string senderAddress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(senderAddress);
        lock (_gate)
        {
            _allowed.Add(senderAddress.Trim());
        }
    }
}
