using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MailDesk.Core.Ai;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Providers.OpenAiCompatible;

/// <summary>
/// OpenAI 相容端點（OpenAI、Ollama、LM Studio、公司閘道等）的配接器：以 <see cref="HttpClient"/> 與 <see cref="System.Text.Json"/>
/// 實作 <c>{基底}/chat/completions</c> 與 <c>{基底}/models</c> 的最小契約，不使用任何 AI 的 SDK。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>只送出模型設定檔（<see cref="AiModelSettings"/>）宣告可以送的參數，取樣參數、<c>tool_choice</c> 與推理強度一律不送；有金鑰時以 <c>Authorization: Bearer</c> 送出。</description></item>
/// <item><description>不跟隨轉址：3xx 以 <see cref="AiFailureKind.Redirected"/> 失敗並附目標的來源，轉址的目標不會收到請求，金鑰因此只送到設定的端點。</description></item>
/// <item><description>不重試、沒有逾時：兩者都由閘道以取消權杖控制。</description></item>
/// <item><description>串流以 <see cref="ServerSentEventParser"/> 解析。收到結束原因而且串流正常結束（<c>[DONE]</c>，或連線在結束原因之後關閉）才產生
/// <see cref="AiResponseCompleted"/>；收到 <c>[DONE]</c> 卻沒有結束原因時原因是 <see cref="AiFinishReason.Other"/>；
/// 連線在結束原因之前結束或中斷時不產生結束事件，而是以 <see cref="AiFailureKind.Network"/> 擲出（之前的事件已經產生）。</description></item>
/// <item><description>模型設定檔沒有宣告串流時送出一般請求，解析完整的本文後依序產生同樣的事件；宣告串流但伺服器回傳 <c>application/json</c> 時也以同樣的方式處理。</description></item>
/// <item><description>例外訊息與日誌不含金鑰、提示詞與回應的內容。</description></item>
/// </list>
/// 傳入的 <see cref="HttpClient"/> 必須不自動轉址（以 <see cref="CreateHttpClient"/> 建立），由這個物件擁有並在處置時一併處置。
/// 無狀態，可以同時被多個呼叫使用。
/// </remarks>
public sealed partial class OpenAiCompatibleAdapter : IAiProviderAdapter, IDisposable
{
    /// <summary>一般請求與模型清單的回應本文上限（位元組）；超過時是 <see cref="AiFailureKind.InvalidResponse"/>。</summary>
    public const int MaxResponseBytes = 16 * 1024 * 1024;

    private const string JsonMediaType = "application/json";
    private const string EventStreamMediaType = "text/event-stream";
    private const string DoneMarker = "[DONE]";

    private readonly HttpClient _client;
    private readonly TimeProvider _time;
    private readonly ILogger<OpenAiCompatibleAdapter> _logger;

    /// <param name="client">送出請求的用戶端；必須不自動轉址（以 <see cref="CreateHttpClient"/> 建立）。</param>
    /// <param name="time">把 <c>retry-after</c> 的 HTTP 日期換算成等待時間的時間來源。</param>
    /// <param name="logger">日誌；只記錄操作、失敗的種類與狀態碼。</param>
    public OpenAiCompatibleAdapter(HttpClient client, TimeProvider time, ILogger<OpenAiCompatibleAdapter> logger)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _client = client;
        _time = time;
        _logger = logger;
    }

    public AiProviderKind Kind => AiProviderKind.OpenAiCompatible;

    /// <summary>
    /// 建立配接器用的用戶端：不自動轉址、不使用 Cookie、不送認證、不要求壓縮，連線定期更換以反映 DNS 的變化；
    /// 沒有逾時（由閘道控制）。
    /// </summary>
    public static HttpClient CreateHttpClient() =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            Credentials = null,
            PreAuthenticate = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">
    /// 連線的種類不是 OpenAI 相容；基底網址不是絕對的 <c>http</c> 或 <c>https</c> 網址、帶使用者資訊、查詢字串或片段；
    /// 或基底網址是 <c>http</c> 而主機不是回送位址（這些情形不送出任何請求）。schema 不是合法的 JSON，或訊息的內容放錯角色。
    /// 這些檢查在呼叫時立即進行，不等到列舉。
    /// </exception>
    public IAsyncEnumerable<AiStreamEvent> StreamAsync(AiConnection connection, AiModelSettings model, AiModelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(request);
        Uri endpoint = Endpoint(connection, "chat/completions");
        bool streaming = model.Capabilities.HasFlag(AiModelCapabilities.Streaming);
        byte[] body = ChatCompletionRequestWriter.Write(model, request, streaming);
        return StreamCoreAsync(endpoint, connection.ApiKey, body, streaming, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <c>GET {基底}/models</c>，取 <c>data[].id</c>（沒有顯示名稱）。404、405、501 是
    /// <see cref="AiModelListResult.NotSupported"/>；3xx 與其他失敗擲出 <see cref="AiModelException"/>；
    /// 本文不是 JSON 或沒有 <c>data</c> 陣列時是 <see cref="AiFailureKind.InvalidResponse"/>。
    /// </remarks>
    /// <exception cref="ArgumentException">連線不符合 <see cref="StreamAsync"/> 列出的條件。</exception>
    public async Task<AiModelListResult> ListModelsAsync(AiConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Uri endpoint = Endpoint(connection, "models");
        using HttpRequestMessage message = CreateRequest(HttpMethod.Get, endpoint, connection.ApiKey, JsonMediaType, content: null);
        using HttpResponseMessage response = await SendAsync(message, Operation.ListModels, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
        {
            return AiModelListResult.NotSupported;
        }

        await EnsureSuccessAsync(response, endpoint, Operation.ListModels, cancellationToken).ConfigureAwait(false);
        byte[] body = await ReadBodyAsync(response, Operation.ListModels, cancellationToken).ConfigureAwait(false);
        using JsonDocument document = Parse(body, Operation.ListModels);
        if (JsonFields.Array(document.RootElement, "data") is not { } data)
        {
            throw Fail(OpenAiErrors.InvalidResponse("The model list has no data array."), Operation.ListModels);
        }

        List<AiModelInfo> models = [];
        foreach (JsonElement entry in data.EnumerateArray())
        {
            if (JsonFields.String(entry, "id") is { Length: > 0 } id)
            {
                models.Add(new AiModelInfo(id, DisplayName: null));
            }
        }

        return new AiModelListResult(true, models);
    }

    public void Dispose() => _client.Dispose();

    /// <summary>
    /// 端點的網址。防禦性地再次檢查設定已經保證的條件：明文的 <c>http</c> 只能用於回送位址，
    /// 否則金鑰與郵件內容會以明文離開這台電腦。
    /// </summary>
    private static Uri Endpoint(AiConnection connection, string path)
    {
        if (connection.Kind != AiProviderKind.OpenAiCompatible)
        {
            throw new ArgumentException("The connection is not for an OpenAI-compatible endpoint.", nameof(connection));
        }

        Uri baseAddress = connection.BaseAddress;
        if (!baseAddress.IsAbsoluteUri
            || (baseAddress.Scheme != Uri.UriSchemeHttps && baseAddress.Scheme != Uri.UriSchemeHttp)
            || baseAddress.UserInfo.Length > 0
            || baseAddress.Query.Length > 0
            || baseAddress.Fragment.Length > 0)
        {
            throw new ArgumentException("The base address must be an absolute http or https URL without user information, query or fragment.", nameof(connection));
        }

        if (baseAddress.Scheme == Uri.UriSchemeHttp && !IsLoopback(baseAddress))
        {
            throw new ArgumentException("A plain http base address is accepted only for a loopback host.", nameof(connection));
        }

        return new Uri(baseAddress.AbsoluteUri.TrimEnd('/') + "/" + path);
    }

    /// <summary>回送位址：<c>localhost</c>、<c>127.0.0.0/8</c>、<c>::1</c>（含 IPv4 對應的 IPv6 形式）。</summary>
    private static bool IsLoopback(Uri address)
    {
        string host = address.IdnHost.Trim('[', ']');
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!IPAddress.TryParse(host, out IPAddress? ip))
        {
            return false;
        }

        return IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip);
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, Uri endpoint, AiApiKey? key, string accept, HttpContent? content)
    {
        var message = new HttpRequestMessage(method, endpoint) { Content = content };
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        if (key is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Value);
        }

        return message;
    }

    private async IAsyncEnumerable<AiStreamEvent> StreamCoreAsync(
        Uri endpoint,
        AiApiKey? key,
        byte[] body,
        bool streaming,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue(JsonMediaType);
        using HttpRequestMessage message = CreateRequest(HttpMethod.Post, endpoint, key, streaming ? EventStreamMediaType : JsonMediaType, content);
        using HttpResponseMessage response = await SendAsync(message, Operation.Chat, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, endpoint, Operation.Chat, cancellationToken).ConfigureAwait(false);

        var accumulator = new ChatCompletionAccumulator();
        List<AiStreamEvent> events = [];
        if (!streaming || string.Equals(response.Content.Headers.ContentType?.MediaType, JsonMediaType, StringComparison.OrdinalIgnoreCase))
        {
            byte[] completion = await ReadBodyAsync(response, Operation.Chat, cancellationToken).ConfigureAwait(false);
            using (JsonDocument document = Parse(completion, Operation.Chat))
            {
                Apply(() => accumulator.AddCompletion(document.RootElement, events));
            }

            events.Add(accumulator.Complete(events));
            foreach (AiStreamEvent item in events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return item;
            }

            yield break;
        }

        Stream stream = await OpenStreamAsync(response, cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            IAsyncEnumerator<string> reader = ServerSentEventParser.ReadAsync(stream, cancellationToken).GetAsyncEnumerator(cancellationToken);
            await using (reader.ConfigureAwait(false))
            {
                while (true)
                {
                    (string? data, Exception? interruption) = await ReadNextAsync(reader, cancellationToken).ConfigureAwait(false);
                    if (data is null)
                    {
                        // 連線結束或中斷：收到結束原因之後視為正常結束，之前則結果不完整
                        if (!accumulator.HasFinishReason)
                        {
                            throw Fail(OpenAiErrors.StreamEndedEarly(interruption), Operation.Chat);
                        }

                        break;
                    }

                    if (data.AsSpan().Trim().SequenceEqual(DoneMarker))
                    {
                        break;
                    }

                    if (string.IsNullOrWhiteSpace(data))
                    {
                        continue;
                    }

                    using (JsonDocument chunk = Parse(data, Operation.Chat))
                    {
                        Apply(() => accumulator.AddChunk(chunk.RootElement, events));
                    }

                    foreach (AiStreamEvent item in events)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        yield return item;
                    }

                    events.Clear();
                }
            }
        }

        AiResponseCompleted? completed = null;
        Apply(() => completed = accumulator.Complete(events));
        events.Add(completed!);
        foreach (AiStreamEvent item in events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }
    }

    /// <summary>讀取下一個事件的資料；串流結束時資料是 <see langword="null"/>，連線中斷時另附中斷的例外。</summary>
    private async Task<(string? Data, Exception? Interruption)> ReadNextAsync(IAsyncEnumerator<string> reader, CancellationToken cancellationToken)
    {
        try
        {
            return await reader.MoveNextAsync().ConfigureAwait(false) ? (reader.Current, null) : (null, null);
        }
        catch (Exception exception) when (exception is IOException or HttpRequestException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (null, exception);
        }
        catch (InvalidDataException)
        {
            throw Fail(OpenAiErrors.InvalidResponse("A server-sent event in the response exceeds the size limit."), Operation.Chat);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, Operation operation, CancellationToken cancellationToken)
    {
        try
        {
            return await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Fail(OpenAiErrors.Network(exception), operation);
        }
    }

    private async Task EnsureSuccessAsync(HttpResponseMessage response, Uri endpoint, Operation operation, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        AiModelException failure = await OpenAiErrors.FromResponseAsync(response, endpoint, _time, cancellationToken).ConfigureAwait(false);
        throw Fail(failure, operation);
    }

    private async Task<Stream> OpenStreamAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Fail(OpenAiErrors.StreamEndedEarly(exception), Operation.Chat);
        }
    }

    /// <summary>讀取完整的本文，最多 <see cref="MaxResponseBytes"/>。</summary>
    private async Task<byte[]> ReadBodyAsync(HttpResponseMessage response, Operation operation, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > MaxResponseBytes)
        {
            throw Fail(OpenAiErrors.InvalidResponse("The response body exceeds the size limit."), operation);
        }

        try
        {
            Stream body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                using var content = new MemoryStream();
                byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
                try
                {
                    int read;
                    while ((read = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        if (content.Length + read > MaxResponseBytes)
                        {
                            throw Fail(OpenAiErrors.InvalidResponse("The response body exceeds the size limit."), operation);
                        }

                        content.Write(buffer, 0, read);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                return content.ToArray();
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Fail(OpenAiErrors.Network(exception), operation);
        }
    }

    private JsonDocument Parse(byte[] json, Operation operation)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw Fail(OpenAiErrors.InvalidResponse("The response is not valid JSON."), operation);
        }
    }

    private JsonDocument Parse(string json, Operation operation)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw Fail(OpenAiErrors.InvalidResponse("A server-sent event in the response is not valid JSON."), operation);
        }
    }

    /// <summary>執行回應的對應；它擲出的失敗記錄在日誌，文字中有不合法的跳脫序列時是格式錯誤。</summary>
    private void Apply(Action map)
    {
        try
        {
            map();
        }
        catch (AiModelException exception)
        {
            throw Fail(exception, Operation.Chat);
        }
        catch (InvalidOperationException)
        {
            // 例如字串中有不成對的 UTF-16 代理字元跳脫序列
            throw Fail(OpenAiErrors.InvalidResponse("The response contains text that cannot be decoded."), Operation.Chat);
        }
    }

    private AiModelException Fail(AiModelException exception, Operation operation)
    {
        RequestFailed(_logger, operation, exception.Kind, exception.StatusCode);
        return exception;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "OpenAI-compatible {Operation} failed: {Kind} (status {StatusCode})")]
    private static partial void RequestFailed(ILogger logger, Operation operation, AiFailureKind kind, int? statusCode);

    private enum Operation
    {
        Chat,
        ListModels,
    }
}
