using System.Net;
using System.Text;
using MailDesk.Core.Compose;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts.Sync;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Compose.Sync;

/// <summary>伺服器上一份草稿副本已經在本機的內容：匯入用的 HTML 與純文字，以及寫進內容檔案區的附件。</summary>
/// <param name="Message">郵件。</param>
/// <param name="Format">內文格式：有 HTML 內文時是 HTML，否則是純文字。</param>
/// <param name="ImportHtml">待轉換的匯入 HTML（已消毒；純文字郵件是每行一個段落）。</param>
/// <param name="Text">純文字。</param>
/// <param name="Attachments">附件與有 Content-ID 的內嵌資源，依部分編號；內容都已在內容檔案區。</param>
internal sealed record PreparedCopy(MessageId Message, DraftFormat Format, string ImportHtml, string Text, IReadOnlyList<PreparedAttachment> Attachments);

/// <summary>一個已經寫進內容檔案區的附件或內嵌資源。</summary>
/// <param name="Section">來源郵件的 MIME 部分編號（重新嘗試時再取一次內容的地方）。</param>
/// <param name="FileName">檔名。</param>
/// <param name="ContentType">MIME 類型。</param>
/// <param name="ContentId">內嵌資源的 Content-ID；一般附件為 <see langword="null"/>。</param>
/// <param name="ContentHash">內容的雜湊。</param>
/// <param name="Size">位元組數。</param>
internal sealed record PreparedAttachment(string Section, string FileName, string ContentType, string? ContentId, string ContentHash, long Size);

/// <summary>
/// 採用其他用戶端修改的版本、建立衝突副本之前，在背景把伺服器上那份副本的內文與附件取到本機：經既有的下載服務下載
/// （下載連線，或連線數不足時同步執行者的命令連線），以內容管線消毒 HTML，附件重新寫進內容檔案區。
/// </summary>
/// <remarks>
/// <para>
/// 同步執行者的迴圈不等待這裡：下載可能要在命令連線上排隊，等待它會讓迴圈卡住。完成或失敗時以 <c>completed</c> 喚醒工作，
/// 下一次執行再以準備好的內容寫入。準備好的內容只在記憶體中；寫入之前會再確認那份副本仍是別人的副本。
/// </para>
/// <para>附件一律經由內容檔案區重新寫入，內容檔案區因此記得它是這次執行寫入的，在參照它的交易提交之前不會被清理。</para>
/// </remarks>
internal sealed partial class DraftContentPreparer : IDisposable
{
    private readonly IStorageReader _reader;
    private readonly IMessageBodySource _bodies;
    private readonly Func<IMessageContentService> _downloads;
    private readonly ContentStore _content;
    private readonly TimeProvider _time;
    private readonly Action _completed;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<MessageId, Entry> _entries = [];

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="bodies">已下載的內文。</param>
    /// <param name="downloads">內文與附件的按需下載（第一次使用時才取得，避免與同步執行者互相依賴）。</param>
    /// <param name="content">內容檔案區。</param>
    /// <param name="time">重試的時間。</param>
    /// <param name="completed">一份副本準備好或失敗時呼叫（喚醒工作）。</param>
    /// <param name="logger">日誌：只記錄郵件識別碼與結果。</param>
    public DraftContentPreparer(
        IStorageReader reader,
        IMessageBodySource bodies,
        Func<IMessageContentService> downloads,
        ContentStore content,
        TimeProvider time,
        Action completed,
        ILogger logger)
    {
        _reader = reader;
        _bodies = bodies;
        _downloads = downloads;
        _content = content;
        _time = time;
        _completed = completed;
        _logger = logger;
    }

    /// <summary>還在等待重試的副本中最早的重試時間；沒有時為 <see langword="null"/>。</summary>
    public DateTimeOffset? NextRetryAt
    {
        get
        {
            lock (_gate)
            {
                DateTimeOffset now = _time.GetUtcNow();
                return _entries.Values
                    .Where(entry => entry.RetryAt is { } at && at > now)
                    .Select(entry => entry.RetryAt)
                    .Min();
            }
        }
    }

    /// <summary>準備好的內容；還沒準備好或失敗時為 <see langword="null"/>。</summary>
    public PreparedCopy? Ready(MessageId message)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(message, out Entry? entry) ? entry.Prepared : null;
        }
    }

    /// <summary>開始準備一份副本：沒有在準備、也沒有準備好時開始；失敗過的等重試時間到了才再開始。</summary>
    public void Request(MessageId message)
    {
        lock (_gate)
        {
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            if (_entries.TryGetValue(message, out Entry? entry)
                && (entry.Running || entry.Prepared is not null || (entry.RetryAt is { } at && at > _time.GetUtcNow())))
            {
                return;
            }

            entry ??= new Entry();
            entry.Running = true;
            _entries[message] = entry;
            _ = Task.Run(() => RunAsync(message, entry), CancellationToken.None);
        }
    }

    /// <summary>不再需要這份副本的內容（已經寫入或不再是別人的副本）。</summary>
    public void Forget(MessageId message)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(message, out Entry? entry) && !entry.Running)
            {
                _entries.Remove(message);
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }

#pragma warning disable CA1031 // 背景的準備沒有呼叫端；任何失敗都記錄並排定重試，不影響同步
    private async Task RunAsync(MessageId message, Entry entry)
    {
        CancellationToken stop;
        try
        {
            stop = _stop.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        PreparedCopy? prepared = null;
        string? failure = null;
        try
        {
            (prepared, failure) = await PrepareAsync(message, stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            failure = exception.GetType().Name;
        }

        lock (_gate)
        {
            entry.Running = false;
            if (prepared is not null)
            {
                entry.Prepared = prepared;
                entry.Failures = 0;
                entry.RetryAt = null;
            }
            else
            {
                entry.Failures++;
                entry.RetryAt = _time.GetUtcNow() + DraftSyncRules.RetryDelay(entry.Failures);
            }
        }

        if (prepared is not null)
        {
            CopyPrepared(_logger, message.Value, prepared.Attachments.Count);
        }
        else
        {
            CopyNotPrepared(_logger, message.Value, failure);
        }

        if (!stop.IsCancellationRequested)
        {
            _completed();
        }
    }
#pragma warning restore CA1031

    /// <summary>取到內文與附件；任何一部分無法取得時傳回失敗的原因。</summary>
    private async Task<(PreparedCopy? Prepared, string? Failure)> PrepareAsync(MessageId message, CancellationToken cancellationToken)
    {
        LoadedSource? source = await _reader.ReadAsync((connection, transaction) => ComposeQueries.Source(connection, transaction, message), cancellationToken).ConfigureAwait(false);
        if (source is null)
        {
            return (null, nameof(ContentOutcome.NotFound));
        }

        BodyReadResult read = await _bodies.ReadBodiesAsync(message, cancellationToken).ConfigureAwait(false);
        if (read.State is BodyReadState.NotDownloaded or BodyReadState.Missing)
        {
            IReadOnlyList<MessageContentResult> results = await _downloads().RequestBodiesAsync(new BodyRequest([message], message), cancellationToken).ConfigureAwait(false);
            ContentOutcome outcome = results.FirstOrDefault(result => result.Message == message).Outcome;
            if (outcome != ContentOutcome.Completed)
            {
                return (null, outcome.ToString());
            }

            read = await _bodies.ReadBodiesAsync(message, cancellationToken).ConfigureAwait(false);
        }

        if (read.State != BodyReadState.Available)
        {
            return (null, read.State.ToString());
        }

        QuoteSource content = await QuoteContent.FromBodiesAsync(read.Bodies, cancellationToken).ConfigureAwait(false);
        var attachments = new List<PreparedAttachment>();
        IEnumerable<(SourcePart Part, string? ContentId)> parts =
        [
            .. source.Message.Attachments.Select(part => (part, (string?)null)),
            .. source.Message.InlineParts.Where(part => part.ContentId is not null).Select(part => (part, part.ContentId)),
        ];
        foreach ((SourcePart part, string? contentId) in parts.OrderBy(p => p.Part.Section, StringComparer.Ordinal))
        {
            using var buffer = new MemoryStream();
            ContentOutcome outcome = await _downloads().DownloadPartAsync(message, part.Section, buffer, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (outcome != ContentOutcome.Completed)
            {
                return (null, outcome.ToString());
            }

            buffer.Position = 0;
            StoredContent stored = await _content.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            attachments.Add(new PreparedAttachment(part.Section, part.FileName, part.ContentType, contentId, stored.Hash.Value, stored.Length));
        }

        bool html = content.Html.Length > 0;
        return (new PreparedCopy(message, html ? DraftFormat.Html : DraftFormat.Plain, html ? content.Html : Paragraphs(content.Text), content.Text, attachments), null);
    }

    /// <summary>純文字的內文轉成匯入用的 HTML：每一行一個段落（HTML 編碼）。</summary>
    private static string Paragraphs(string text)
    {
        var html = new StringBuilder();
        foreach (string line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            html.Append("<p>").Append(line.Length == 0 ? "<br>" : WebUtility.HtmlEncode(line)).Append("</p>");
        }

        return html.ToString();
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Draft sync: the content of server copy {MessageId} is ready ({Attachments} attachment(s))")]
    private static partial void CopyPrepared(ILogger logger, long messageId, int attachments);

    [LoggerMessage(Level = LogLevel.Information, Message = "Draft sync: the content of server copy {MessageId} could not be prepared ({Failure}); it is retried later")]
    private static partial void CopyNotPrepared(ILogger logger, long messageId, string? failure);

    /// <summary>一份副本的準備狀態。</summary>
    private sealed class Entry
    {
        public bool Running { get; set; }

        public PreparedCopy? Prepared { get; set; }

        public int Failures { get; set; }

        public DateTimeOffset? RetryAt { get; set; }
    }
}
