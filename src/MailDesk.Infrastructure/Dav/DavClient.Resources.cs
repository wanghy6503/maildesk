using System.Globalization;
using System.Text;
using MailDesk.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Dav;

public sealed partial class DavClient
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// 讀取一個資源（<c>GET</c>）。成功時附上內容與 ETag；超過單一資源的上限時是 <see cref="DavResourceOutcome.TooLarge"/>。
    /// 其他結果的分類同 <see cref="UpdateAsync"/>。
    /// </summary>
    /// <exception cref="DavException">網址不能送出、轉址失敗、憑證不受信任，或伺服器回應無法解讀的狀態。</exception>
    public Task<DavResourceResult> GetAsync(Uri href, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(href);
        return ResourceRequestAsync(
            new DavRequest(HttpMethod.Get, DavHref.Canonical(href)) { FollowRedirects = true, MaxBodyBytes = _options.MaxResourceBytes },
            cancellationToken);
    }

    /// <summary>
    /// 在集合中建立新的資源：<c>PUT</c> 到 <paramref name="resourceName"/>，帶 <c>If-None-Match: *</c>，
    /// 所以同名的資源已存在時是 <see cref="DavResourceOutcome.VersionConflict"/>，不會覆寫。名稱以 <see cref="DavResourceNames.Create"/> 產生。
    /// </summary>
    /// <exception cref="ArgumentException">名稱不是單一的路徑段（空白、含斜線、<c>.</c> 或 <c>..</c>）。</exception>
    /// <exception cref="DavException">網址不能送出、憑證不受信任，或伺服器回應無法解讀的狀態（例如轉址）。</exception>
    public Task<DavResourceResult> CreateAsync(Uri collection, string resourceName, string content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(content);
        Uri href = ResourceUri(collection, resourceName);
        return ResourceRequestAsync(
            new DavRequest(HttpMethod.Put, href) { Body = Utf8.GetBytes(content), IfNoneMatchAny = true, MaxBodyBytes = MaxErrorBodyBytes },
            cancellationToken);
    }

    /// <summary>
    /// 修改既有的資源：<c>PUT</c> 帶 <c>If-Match: <paramref name="etag"/></c>。結果：成功（新的 ETag；沒有回傳可用的 ETag 時
    /// <see cref="DavResourceResult.NeedsReadBack"/>）、版本衝突（412）、不存在（404、410）、被拒絕（403、409、413、415 與其他 4xx）、
    /// 暫時錯誤（5xx、408、429、逾時、連線錯誤，附 <c>Retry-After</c>）、帳密被拒（401）。
    /// </summary>
    /// <exception cref="DavException">網址不能送出、憑證不受信任，或伺服器回應無法解讀的狀態（例如轉址）。</exception>
    public Task<DavResourceResult> UpdateAsync(Uri href, string etag, string content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(href);
        ArgumentException.ThrowIfNullOrWhiteSpace(etag);
        ArgumentNullException.ThrowIfNull(content);
        return ResourceRequestAsync(
            new DavRequest(HttpMethod.Put, DavHref.Canonical(href)) { Body = Utf8.GetBytes(content), IfMatch = etag, MaxBodyBytes = MaxErrorBodyBytes },
            cancellationToken);
    }

    /// <summary>刪除資源：<c>DELETE</c> 帶 <c>If-Match: <paramref name="etag"/></c>。結果的分類同 <see cref="UpdateAsync"/>。</summary>
    /// <exception cref="DavException">同 <see cref="UpdateAsync"/>。</exception>
    public Task<DavResourceResult> DeleteAsync(Uri href, string etag, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(href);
        ArgumentException.ThrowIfNullOrWhiteSpace(etag);
        return ResourceRequestAsync(
            new DavRequest(HttpMethod.Delete, DavHref.Canonical(href)) { IfMatch = etag, MaxBodyBytes = MaxErrorBodyBytes },
            cancellationToken);
    }

    /// <summary>集合中名為 <paramref name="resourceName"/> 的資源的網址。名稱跳脫後成為集合下的單一路徑段。</summary>
    private static Uri ResourceUri(Uri collection, string resourceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
        if (resourceName is "." or ".." || resourceName.IndexOfAny(['/', '\\']) >= 0 || resourceName.Any(char.IsControl))
        {
            throw new ArgumentException("The resource name must be a single path segment.", nameof(resourceName));
        }

        return DavHref.Canonical(new Uri(DavHref.AsCollection(collection), Uri.EscapeDataString(resourceName)));
    }

    private async Task<DavResourceResult> ResourceRequestAsync(DavRequest request, CancellationToken cancellationToken)
    {
        DavHttpResponse response;
        try
        {
            response = await SendAsync(request, cancellationToken);
        }
        catch (DavException ex) when (ex.Failure == DavFailure.Network)
        {
            return new DavResourceResult(DavResourceOutcome.Transient, request.Url) { Error = ex.Error };
        }

        return Classify(request, response);
    }

    private DavResourceResult Classify(DavRequest request, DavHttpResponse response)
    {
        int status = response.Status;
        if (status is >= 200 and < 300)
        {
            if (request.Method == HttpMethod.Get)
            {
                return response.BodyTooLarge
                    ? new DavResourceResult(DavResourceOutcome.TooLarge, request.Url) { StatusCode = status, ETag = response.ETag }
                    : new DavResourceResult(DavResourceOutcome.Succeeded, request.Url) { StatusCode = status, ETag = response.ETag, Content = Decode(response.Body) };
            }

            bool usable = response.ETag is { } etag && !etag.StartsWith("W/", StringComparison.Ordinal);
            return new DavResourceResult(DavResourceOutcome.Succeeded, request.Url) { StatusCode = status, ETag = response.ETag, NeedsReadBack = !usable };
        }

        string diagnostic = "http=" + status.ToString(CultureInfo.InvariantCulture);
        (DavResourceOutcome outcome, MailErrorReason reason) = status switch
        {
            401 => (DavResourceOutcome.CredentialRejected, MailErrorReason.CredentialRejected),
            404 or 410 => (DavResourceOutcome.NotFound, MailErrorReason.MessageMissing),
            412 => (DavResourceOutcome.VersionConflict, MailErrorReason.CommandRejected),
            408 or 429 or >= 500 => (DavResourceOutcome.Transient, MailErrorReason.ServerUnavailable),
            >= 400 => (DavResourceOutcome.Rejected, MailErrorReason.CommandRejected),
            _ => throw Failed(request.Method, DavErrors.Status(status, response.RetryAfter)),
        };

        string? condition = outcome is DavResourceOutcome.Rejected or DavResourceOutcome.VersionConflict && !response.BodyTooLarge
            ? DavXml.ErrorCondition(response.Body, MaxErrorBodyBytes)?.LocalName
            : null;
        ResourceRequestFailed(_logger, request.Method.Method, outcome, status, condition);
        return new DavResourceResult(outcome, request.Url)
        {
            StatusCode = status,
            RetryAfter = outcome == DavResourceOutcome.Transient ? response.RetryAfter : null,
            Condition = condition,
            Error = new MailError(reason, diagnostic),
        };
    }

    private static string Decode(byte[] body)
    {
        string text = Utf8.GetString(body);
        return Crlf(text.StartsWith('\uFEFF') ? text[1..] : text);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "DAV {Method} of a resource ended with {Outcome} (status {Status}, condition {Condition})")]
    private static partial void ResourceRequestFailed(ILogger logger, string method, DavResourceOutcome outcome, int status, string? condition);
}
