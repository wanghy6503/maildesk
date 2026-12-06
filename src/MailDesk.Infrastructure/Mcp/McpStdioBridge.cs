using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MailDesk.Infrastructure.Mcp;

/// <summary>標準輸入輸出模式的結果。</summary>
public enum McpStdioOutcome
{
    /// <summary>標準輸入結束（用戶端關閉）；工作階段已結束。</summary>
    Completed,

    /// <summary>
    /// 開始時找不到可以連線的 MailDesk（沒有執行、MCP 沒有啟用或權杖讀不到）；已經以 JSON-RPC 錯誤說明原因，程序應以非零的結束代碼結束。
    /// </summary>
    Unavailable,
}

/// <summary>
/// 標準輸入輸出模式：把標準輸入的 JSON-RPC 訊息（一行一則）轉送到同一個設定檔中執行中的 MailDesk 的 HTTP 端點，
/// 把回應（JSON 或事件串流中的每則訊息）一行一則寫到標準輸出。標準輸出只寫協定的內容，診斷寫到另外給的文字輸出（標準錯誤）。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>連接埠與權杖每次需要時從 <see cref="IMcpEndpointSource"/> 讀取；被拒絕（401）時重新讀取一次，所以權杖重新產生之後自動使用新的。</item>
/// <item>開始時連不上（MailDesk 沒有執行、MCP 沒有啟用或權杖讀不到）：以 JSON-RPC 錯誤回覆第一個請求並結束（<see cref="McpStdioOutcome.Unavailable"/>）。
/// 已經連上之後才連不上時，只以錯誤回覆那個請求，MailDesk 再次執行後繼續轉送。</item>
/// <item>工作階段已結束（MailDesk 重新啟動、閒置逾時）時，以原本的 <c>initialize</c> 重新建立工作階段再轉送一次，用戶端不需要處理。</item>
/// <item>請求同時轉送，回應依完成的順序寫出；通知與回應依讀到的順序轉送。標準輸入結束時等待進行中的請求，再結束工作階段。</item>
/// </list>
/// </remarks>
public sealed class McpStdioBridge : IDisposable
{
    private const string NotRunning =
        "MailDesk is not running for this profile, or its MCP server is not turned on. Start MailDesk and turn on the MCP server in AI settings.";

    private const string NotEnabled =
        "The MCP server is not turned on in MailDesk for this profile. Turn it on in MailDesk under AI settings, MCP.";

    private const string TokenUnreadable =
        "MailDesk's MCP token cannot be read by this Windows user. Regenerate the token in MailDesk under AI settings, MCP.";

    private const string InitializedNotification = """{"jsonrpc":"2.0","method":"notifications/initialized"}""";

    private const string SessionHeader = "Mcp-Session-Id";
    private const string ProtocolVersionHeader = "MCP-Protocol-Version";

    /// <summary>比伺服器的單一回應上限長一點；伺服器沒有回應時不會無限期等待。</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan EndSessionTimeout = TimeSpan.FromSeconds(2);

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly IMcpEndpointSource _endpoints;
    private readonly TextWriter _diagnostics;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _output = new(1, 1);
    private readonly SemaphoreSlim _reinitialize = new(1, 1);
    private readonly Lock _state = new();
    private McpEndpointLookup? _endpoint;
    private string? _sessionId;
    private string? _protocolVersion;
    private string? _initialize;
    private bool _connected;

    /// <param name="endpoints">端點與權杖的來源。</param>
    /// <param name="diagnostics">診斷的輸出（標準錯誤）；不會寫入權杖與訊息的內容。</param>
    /// <param name="handler">HTTP 的處理常式；<see langword="null"/> 時直接連線（不經過代理伺服器、不跟隨轉址）。</param>
    public McpStdioBridge(IMcpEndpointSource endpoints, TextWriter diagnostics, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(diagnostics);
        _endpoints = endpoints;
        _diagnostics = TextWriter.Synchronized(diagnostics);
        _http = new HttpClient(handler ?? new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) })
        {
            Timeout = RequestTimeout,
        };
    }

    /// <summary>轉送到標準輸入結束為止。</summary>
    /// <param name="input">標準輸入：一行一則 JSON-RPC 訊息（UTF-8）。</param>
    /// <param name="output">標準輸出：只寫一行一則的 JSON-RPC 訊息（UTF-8）。</param>
    /// <param name="cancellationToken">取消轉送。</param>
    public async Task<McpStdioOutcome> RunAsync(Stream input, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        using var reader = new StreamReader(input, Utf8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        var pending = new List<Task>();
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (Message.Parse(line) is not { } message)
            {
                await WriteAsync(output, McpJsonRpc.Error(null, McpJsonRpc.ParseErrorCode, "Parse error: the line is not a JSON-RPC message."), cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!IsConnected)
            {
                // 連上之前依序處理：第一個請求就連不上時說明原因並結束
                if (!await ForwardAsync(message, output, cancellationToken).ConfigureAwait(false))
                {
                    return McpStdioOutcome.Unavailable;
                }

                continue;
            }

            if (message.IsRequest)
            {
                pending.RemoveAll(task => task.IsCompleted);
                pending.Add(ForwardInBackgroundAsync(message, output, cancellationToken));
            }
            else
            {
                await ForwardAsync(message, output, cancellationToken).ConfigureAwait(false);
            }
        }

        await Task.WhenAll(pending).ConfigureAwait(false);
        await EndSessionAsync().ConfigureAwait(false);
        return McpStdioOutcome.Completed;
    }

    public void Dispose()
    {
        _http.Dispose();
        _output.Dispose();
        _reinitialize.Dispose();
    }

    private bool IsConnected
    {
        get
        {
            lock (_state)
            {
                return _connected;
            }
        }
    }

    private async Task ForwardInBackgroundAsync(Message message, Stream output, CancellationToken cancellationToken)
    {
        try
        {
            await ForwardAsync(message, output, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
#pragma warning disable CA1031 // 一個請求的非預期失敗以錯誤回覆它，不中斷其他請求的轉送
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Diagnose($"Forwarding a request failed unexpectedly: {exception.GetType().Name}");
            await ReplyErrorAsync(message, "MailDesk could not complete the request.", output, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>轉送一則訊息並寫出回應。</summary>
    /// <returns>MailDesk 有回應（不論結果）；連不上或沒有啟用時為 <see langword="false"/>（已經以錯誤回覆）。</returns>
    private async Task<bool> ForwardAsync(Message message, Stream output, CancellationToken cancellationToken)
    {
        if (message.IsInitialize)
        {
            lock (_state)
            {
                _initialize = message.Text;
                _sessionId = null;
                _protocolVersion = null;
            }
        }

        for (int attempt = 0; ; attempt++)
        {
            McpEndpointLookup endpoint = CurrentEndpoint();
            if (endpoint.Availability != McpEndpointAvailability.Available)
            {
                await ReplyErrorAsync(message, endpoint.Availability == McpEndpointAvailability.NotEnabled ? NotEnabled : TokenUnreadable, output, cancellationToken).ConfigureAwait(false);
                return false;
            }

            string? session = SessionId;
            HttpResponseMessage response;
            try
            {
                response = await SendAsync(endpoint, HttpMethod.Post, message.Text, session, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                ForgetEndpoint();
                await ReplyErrorAsync(message, NotRunning, output, cancellationToken).ConfigureAwait(false);
                return false;
            }

            using (response)
            {
                if (attempt == 0 && response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    // 權杖可能已重新產生：重新讀取一次
                    ForgetEndpoint();
                    continue;
                }

                if (attempt == 0 && response.StatusCode == HttpStatusCode.NotFound && session is not null && !message.IsInitialize
                    && await ReinitializeAsync(session, cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }

                lock (_state)
                {
                    _connected = true;
                }

                await RelayAsync(message, response, output, cancellationToken).ConfigureAwait(false);
                return true;
            }
        }
    }

    /// <summary>把回應寫到標準輸出；初始化成功時先記下工作階段與協定版本，用戶端的下一個請求才帶得到它們。</summary>
    private async Task RelayAsync(Message message, HttpResponseMessage response, Stream output, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            await RelayFailureAsync(message, response, output, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (message.IsInitialize && response.Headers.TryGetValues(SessionHeader, out IEnumerable<string>? values))
        {
            lock (_state)
            {
                _sessionId = values.FirstOrDefault();
            }
        }

        await foreach (JsonNode reply in ReadMessagesAsync(response, cancellationToken).ConfigureAwait(false))
        {
            if (message.IsInitialize)
            {
                RememberProtocolVersion(reply);
            }

            await WriteAsync(output, reply.ToJsonString(), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 失敗的回應：本文是 JSON-RPC 錯誤時原樣轉出（沒有識別碼時補上請求的識別碼），否則依狀態碼說明。通知與回應沒有可以回覆的對象，只寫診斷。
    /// </summary>
    private async Task RelayFailureAsync(Message message, HttpResponseMessage response, Stream output, CancellationToken cancellationToken)
    {
        JsonObject? error = null;
        try
        {
            if (response.Content.Headers.ContentType?.MediaType == "application/json"
                && JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)) is JsonObject body
                && body["error"] is JsonObject)
            {
                error = body;
            }
        }
        catch (JsonException)
        {
        }

        if (!message.IsRequest)
        {
            Diagnose($"MailDesk did not accept a {(message.IsResponse ? "response" : "notification")}: HTTP {(int)response.StatusCode}");
            return;
        }

        if (error is null)
        {
            await ReplyErrorAsync(message, Describe(response.StatusCode), output, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (error["id"] is null)
        {
            error["id"] = message.Id?.DeepClone();
        }

        await WriteAsync(output, error.ToJsonString(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 工作階段已結束：以原本的 <c>initialize</c> 重新建立，丟棄它的回應（用戶端已經初始化過），再送出 <c>notifications/initialized</c>。
    /// 同時有多個請求發現時只重新建立一次。
    /// </summary>
    /// <returns>可以重試原本的請求。</returns>
    private async Task<bool> ReinitializeAsync(string expired, CancellationToken cancellationToken)
    {
        await _reinitialize.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? initialize;
            lock (_state)
            {
                if (_sessionId != expired)
                {
                    return true;
                }

                initialize = _initialize;
                _sessionId = null;
                _protocolVersion = null;
            }

            McpEndpointLookup endpoint = CurrentEndpoint();
            if (initialize is null || endpoint.Availability != McpEndpointAvailability.Available)
            {
                return false;
            }

            using (HttpResponseMessage response = await SendAsync(endpoint, HttpMethod.Post, initialize, null, cancellationToken).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode || !response.Headers.TryGetValues(SessionHeader, out IEnumerable<string>? values))
                {
                    return false;
                }

                lock (_state)
                {
                    _sessionId = values.FirstOrDefault();
                }

                await foreach (JsonNode reply in ReadMessagesAsync(response, cancellationToken).ConfigureAwait(false))
                {
                    RememberProtocolVersion(reply);
                }
            }

            using HttpResponseMessage initialized = await SendAsync(endpoint, HttpMethod.Post, InitializedNotification, SessionId, cancellationToken).ConfigureAwait(false);
            Diagnose("The MCP session ended in MailDesk; a new session was started.");
            return initialized.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        finally
        {
            _reinitialize.Release();
        }
    }

    /// <summary>標準輸入結束：限時結束工作階段，讓 MailDesk 立即釋放名額；失敗不影響結束。</summary>
    private async Task EndSessionAsync()
    {
        McpEndpointLookup? endpoint;
        string? session;
        lock (_state)
        {
            endpoint = _endpoint;
            session = _sessionId;
        }

        if (session is null || endpoint is not { Availability: McpEndpointAvailability.Available })
        {
            return;
        }

        using var timeout = new CancellationTokenSource(EndSessionTimeout);
        try
        {
            using HttpResponseMessage response = await SendAsync(endpoint, HttpMethod.Delete, null, session, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
        }
    }

    private Task<HttpResponseMessage> SendAsync(McpEndpointLookup endpoint, HttpMethod method, string? body, string? session, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, endpoint.Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (session is not null)
        {
            request.Headers.TryAddWithoutValidation(SessionHeader, session);
            if (ProtocolVersion is { } version)
            {
                request.Headers.TryAddWithoutValidation(ProtocolVersionHeader, version);
            }
        }

        if (body is not null)
        {
            request.Content = new StringContent(body, Utf8, "application/json");
        }

        return SendAndReleaseAsync(request, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAndReleaseAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using (request)
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>回應中的每則 JSON-RPC 訊息：JSON 本文是一則；事件串流中每個事件的資料是一則。無法剖析的略過並寫診斷。</summary>
    private async IAsyncEnumerable<JsonNode> ReadMessagesAsync(HttpResponseMessage response, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? media = response.Content.Headers.ContentType?.MediaType;
        if (media == "text/event-stream")
        {
            using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await foreach (string data in ReadEventsAsync(stream, cancellationToken).ConfigureAwait(false))
            {
                if (ParseOrDiagnose(data) is { } node)
                {
                    yield return node;
                }
            }
        }
        else if (media == "application/json")
        {
            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (text.Length > 0 && ParseOrDiagnose(text) is { } node)
            {
                yield return node;
            }
        }
    }

    /// <summary>事件串流（Server-Sent Events）中每個事件的資料；多行的資料以換行相接，註解與其他欄位略過。</summary>
    private static async IAsyncEnumerable<string> ReadEventsAsync(Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: false);
        var data = new StringBuilder();
        bool hasData = false;
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0)
            {
                if (hasData)
                {
                    yield return data.ToString();
                    data.Clear();
                    hasData = false;
                }

                continue;
            }

            if (line[0] == ':')
            {
                continue;
            }

            int colon = line.IndexOf(':', StringComparison.Ordinal);
            string field = colon < 0 ? line : line[..colon];
            if (field != "data")
            {
                continue;
            }

            string value = colon < 0 ? string.Empty : line[(colon + 1)..];
            if (value.StartsWith(' '))
            {
                value = value[1..];
            }

            if (hasData)
            {
                data.Append('\n');
            }

            data.Append(value);
            hasData = true;
        }

        if (hasData)
        {
            yield return data.ToString();
        }
    }

    private JsonNode? ParseOrDiagnose(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            Diagnose("MailDesk sent a message that is not valid JSON; it was skipped.");
            return null;
        }
    }

    private void RememberProtocolVersion(JsonNode reply)
    {
        if (reply is JsonObject { } message
            && message["result"] is JsonObject result
            && result["protocolVersion"] is JsonValue value
            && value.TryGetValue(out string? version))
        {
            lock (_state)
            {
                _protocolVersion = version;
            }
        }
    }

    private async Task ReplyErrorAsync(Message message, string text, Stream output, CancellationToken cancellationToken)
    {
        if (message.IsRequest)
        {
            await WriteAsync(output, McpJsonRpc.Error(message.Id, McpJsonRpc.ServerErrorCode, text), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            Diagnose(text);
        }
    }

    private async Task WriteAsync(Stream output, string json, CancellationToken cancellationToken)
    {
        byte[] bytes = Utf8.GetBytes(json + "\n");
        await _output.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _output.Release();
        }
    }

    private static string Describe(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => "MailDesk rejected the MCP token. Regenerate the token in MailDesk or restart this client.",
        HttpStatusCode.Forbidden => "MailDesk rejected the request.",
        HttpStatusCode.NotFound => "The MCP session in MailDesk has ended. Restart this client to start a new session.",
        HttpStatusCode.RequestEntityTooLarge => "The request is larger than MailDesk accepts (1 MiB).",
        HttpStatusCode.ServiceUnavailable => "MailDesk already has the maximum number of MCP sessions. Close another MCP client and try again.",
        _ => $"MailDesk could not handle the request (HTTP {(int)status}).",
    };

    private void Diagnose(string text) => _diagnostics.WriteLine("MailDesk MCP: " + text);

    private McpEndpointLookup CurrentEndpoint()
    {
        lock (_state)
        {
            if (_endpoint is { } cached)
            {
                return cached;
            }
        }

        McpEndpointLookup read = _endpoints.Read();
        lock (_state)
        {
            _endpoint = read.Availability == McpEndpointAvailability.Available ? read : null;
        }

        return read;
    }

    private void ForgetEndpoint()
    {
        lock (_state)
        {
            _endpoint = null;
        }
    }

    private string? SessionId
    {
        get
        {
            lock (_state)
            {
                return _sessionId;
            }
        }
    }

    private string? ProtocolVersion
    {
        get
        {
            lock (_state)
            {
                return _protocolVersion;
            }
        }
    }

    /// <summary>標準輸入的一則訊息：原文（原樣轉送）、識別碼與方法。</summary>
    private sealed record Message(string Text, JsonNode? Id, string? Method, bool HasId)
    {
        /// <summary>需要回覆的請求：有方法也有識別碼。</summary>
        public bool IsRequest => Method is not null && HasId;

        /// <summary>用戶端對伺服器請求的回覆：有識別碼、沒有方法。</summary>
        public bool IsResponse => Method is null && HasId;

        public bool IsInitialize => IsRequest && Method == "initialize";

        public static Message? Parse(string line)
        {
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(line);
            }
            catch (JsonException)
            {
                return null;
            }

            if (node is JsonArray)
            {
                // 舊版協定的批次：原樣轉送，沒有單一的識別碼
                return new Message(line, null, null, false);
            }

            if (node is not JsonObject message)
            {
                return null;
            }

            string? method = message["method"] is JsonValue value && value.TryGetValue(out string? name) ? name : null;
            return new Message(line, message["id"]?.DeepClone(), method, message.ContainsKey("id"));
        }
    }
}
