using System.Globalization;
using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Reading;
using MailDesk.Infrastructure.Rendering;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Compose;

/// <summary>
/// 引文的顯示用 HTML（編輯器以沒有任何能力的沙箱框架顯示它）：以單一安全渲染服務處理引文節點保存的 HTML，
/// <c>cid:</c> 參照換成這份草稿內嵌附件的 <c>data:</c> 網址，任何遠端內容都不取得。
/// </summary>
/// <remarks>
/// 渲染服務以郵件與部分編號讀取內嵌部分；這裡另外建立一個實例，郵件的識別碼代表草稿、部分編號代表附件的識別碼，
/// 所以草稿的引文與郵件的閱讀走同一套消毒、資源改寫與上限，結果的快取也與閱讀區的分開。
/// </remarks>
public sealed class DraftQuoteRenderer
{
    private readonly IStorageReader _reader;
    private readonly MessageRenderer _renderer;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="content">內容檔案區。</param>
    /// <param name="logger">渲染服務的日誌。</param>
    public DraftQuoteRenderer(IStorageReader reader, ContentStore content, ILogger<MessageRenderer> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _renderer = new MessageRenderer(new DraftPartContent(reader, content), new NoRemoteImages(), logger);
    }

    /// <summary>引文的顯示用 HTML；草稿不存在時以沒有內嵌圖片的方式處理。</summary>
    public async Task<string> RenderAsync(DraftId draft, string quoteHtml, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(quoteHtml);
        (long account, List<InlineRow> inline) = await _reader.ReadAsync(
            (connection, transaction) => (
                connection.ExecuteScalar<long?>("SELECT account_id FROM draft WHERE id = @id", new { id = draft.Value }, transaction) ?? 0,
                connection.Query<InlineRow>(
                    """
                    SELECT id AS Id, content_id AS ContentId, content_type AS ContentType, size AS Size FROM draft_attachment
                    WHERE draft_id = @id AND content_id IS NOT NULL AND state = 'ready' ORDER BY ordinal
                    """,
                    new { id = draft.Value },
                    transaction).AsList()),
            cancellationToken).ConfigureAwait(false);
        var request = new MessageRenderRequest(
            new MessageId(draft.Value),
            [new BodyText("1", BodyTextFormat.Html, quoteHtml)],
            [.. inline.Select(row => new InlinePartInfo(row.Id.ToString(CultureInfo.InvariantCulture), row.ContentId, row.ContentType, row.Size, IsDownloaded: true))],
            new MessageRenderContext(new AccountId(account), SenderAddress: null, HasJunkPlacement: false, RemoteContentAllowed: false, ShowOriginalColors: true, ReaderColorScheme.Light));
        RenderedMessage rendered = await _renderer.RenderAsync(request, cancellationToken).ConfigureAwait(false);
        return rendered.FrameContent;
    }

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class InlineRow
    {
        public long Id { get; init; }

        public string? ContentId { get; init; }

        public string ContentType { get; init; } = string.Empty;

        public long Size { get; init; }
    }
#pragma warning restore CA1812

    /// <summary>草稿的已就緒附件：郵件的識別碼是草稿，部分編號是附件的識別碼。</summary>
    private sealed class DraftPartContent(IStorageReader reader, ContentStore content) : IMessagePartContent
    {
        public async ValueTask<OpenedPart?> OpenAsync(MessageId message, string section, CancellationToken cancellationToken = default)
        {
            if (!long.TryParse(section, NumberStyles.None, CultureInfo.InvariantCulture, out long attachment))
            {
                return null;
            }

            (string? Hash, string ContentType)? row = await reader.ReadAsync(
                (connection, transaction) => connection.Query<(string?, string)>(
                    "SELECT content_hash, content_type FROM draft_attachment WHERE id = @id AND draft_id = @draft AND state = 'ready'",
                    new { id = attachment, draft = message.Value },
                    transaction).Select(r => ((string?, string)?)r).FirstOrDefault(),
                cancellationToken).ConfigureAwait(false);
            if (row is not { } found || !ContentHash.TryParse(found.Hash, out ContentHash hash) || !content.TryOpenRead(hash, out Stream? stream))
            {
                return null;
            }

            return new OpenedPart(stream, found.ContentType.Split(';', 2)[0].Trim().ToLowerInvariant(), stream.Length);
        }
    }

    /// <summary>引文的顯示從不取得遠端內容；渲染服務在不允許遠端內容時本來就不會呼叫它。</summary>
    private sealed class NoRemoteImages : IRemoteImageFetcher
    {
        public Task<RemoteImageResult> FetchAsync(MessageId message, Uri url, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteImageResult(RemoteImageOutcome.Refused));
    }
}
