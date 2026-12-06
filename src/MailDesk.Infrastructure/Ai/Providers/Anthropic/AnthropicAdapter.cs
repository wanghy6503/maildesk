using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using Anthropic.Models.Models;
using MailDesk.Core.Ai;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Providers.Anthropic;

/// <summary>
/// Anthropic Messages API 的配接器，使用官方 SDK（<c>Anthropic</c> 套件）。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>每次呼叫以連線的基底網址與金鑰建立 SDK 的用戶端；金鑰與權杖都明確給定（沒有金鑰時都是空值），
/// SDK 因此不讀取環境變數、設定檔或其他的認證來源，只送出連線的金鑰，而且只送到連線設定的端點。</description></item>
/// <item><description>SDK 的重試關閉、逾時比閘道的整體逾時長、遙測關閉：重試與逾時由閘道以取消權杖統一控制，請求內容不進入任何追蹤。</description></item>
/// <item><description>使用自己的連線（不自動轉址、不使用 Cookie、不送認證、不要求壓縮）：3xx 以 <see cref="AiFailureKind.Redirected"/> 失敗並附目標的來源，
/// 轉址的目標不會收到請求。</description></item>
/// <item><description>請求的對應見 <see cref="AnthropicRequestBuilder"/>，回應的對應見 <see cref="AnthropicResponseAccumulator"/>：
/// 收到訊息結束事件才產生 <see cref="AiResponseCompleted"/>；串流在那之前結束或中斷時以 <see cref="AiFailureKind.Network"/> 擲出（之前的事件已經產生）。</description></item>
/// <item><description>模型設定檔沒有宣告串流時送出一般請求，完成後依序產生同樣的事件。</description></item>
/// <item><description>例外訊息與日誌不含金鑰、提示詞與回應的內容；SDK 的例外（訊息含回應本文）不會被附上。</description></item>
/// </list>
/// 無狀態，可以同時被多個呼叫使用；處置時關閉共用的連線。
/// </remarks>
public sealed partial class AnthropicAdapter : IAiProviderAdapter, IDisposable
{
    /// <summary>模型清單每頁的數量（API 允許的上限）。</summary>
    private const int ModelPageSize = 1000;

    /// <summary>模型清單最多讀取的頁數；伺服器一直回報還有下一頁時不會無限讀取。</summary>
    private const int MaxModelPages = 20;

    /// <summary>
    /// SDK 的逾時。逾時由閘道以取消權杖控制（互動 10 分鐘、背景 20 分鐘），所以這裡取一個一定比它長的值；
    /// 不用無限，因為 SDK 會把這個值以標頭告訴伺服器，無限會被寫成負數。
    /// </summary>
    private static readonly TimeSpan SdkTimeout = TimeSpan.FromHours(2);

    private readonly SocketsHttpHandler _transport = new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        Credentials = null,
        PreAuthenticate = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    private readonly TimeProvider _time;
    private readonly ILogger<AnthropicAdapter> _logger;

    /// <param name="time">把 <c>retry-after</c> 的 HTTP 日期換算成等待時間的時間來源。</param>
    /// <param name="logger">日誌；只記錄操作、失敗的種類與狀態碼。</param>
    public AnthropicAdapter(TimeProvider time, ILogger<AnthropicAdapter> logger)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _time = time;
        _logger = logger;
    }

    public AiProviderKind Kind => AiProviderKind.Anthropic;

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">
    /// 連線的種類不是 Anthropic；基底網址不是絕對的 <c>http</c> 或 <c>https</c> 網址、帶使用者資訊、查詢字串或片段；
    /// 或基底網址是 <c>http</c> 而主機不是回送位址（這些情形不送出任何請求）。schema、工具呼叫的參數或不透明內容不是合法的 JSON，
    /// 或訊息的內容放錯角色。這些檢查在呼叫時立即進行，不等到列舉。
    /// </exception>
    public IAsyncEnumerable<AiStreamEvent> StreamAsync(AiConnection connection, AiModelSettings model, AiModelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(request);
        string baseUrl = BaseUrl(connection);
        MessageCreateParams parameters = AnthropicRequestBuilder.Build(model, request);
        return model.Capabilities.HasFlag(AiModelCapabilities.Streaming)
            ? StreamCoreAsync(connection.ApiKey, baseUrl, parameters, cancellationToken)
            : CompleteCoreAsync(connection.ApiKey, baseUrl, parameters, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Models API（<c>GET {基底}/v1/models</c>，依頁讀取），取每個模型的識別碼與顯示名稱。404、405、501 是
    /// <see cref="AiModelListResult.NotSupported"/>（例如不提供清單的代理伺服器）；3xx 與其他失敗擲出 <see cref="AiModelException"/>；
    /// 本文不是預期的格式時是 <see cref="AiFailureKind.InvalidResponse"/>。沒有識別碼的項目被略過。
    /// </remarks>
    /// <exception cref="ArgumentException">連線不符合 <see cref="StreamAsync"/> 列出的條件。</exception>
    public async Task<AiModelListResult> ListModelsAsync(AiConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        string baseUrl = BaseUrl(connection);
        using var call = new Call(_transport, _time, connection.ApiKey, baseUrl);
        List<AiModelInfo> models = [];
        try
        {
            ModelListPage page = await call.Client.Models.List(new ModelListParams { Limit = ModelPageSize }, cancellationToken).ConfigureAwait(false);
            for (int pages = 1; ; pages++)
            {
                foreach (ModelInfo info in page.Items)
                {
                    if (RawString(info.RawData, "id") is { Length: > 0 } id)
                    {
                        models.Add(new AiModelInfo(id, RawString(info.RawData, "display_name")));
                    }
                }

                if (pages >= MaxModelPages || !page.HasNext())
                {
                    break;
                }

                page = await page.Next(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (AnthropicApiException) when (call.Capture.StatusCode is 404 or 405 or 501)
        {
            return AiModelListResult.NotSupported;
        }
        catch (Exception exception) when (IsCallFailure(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Fail(AnthropicErrors.FromException(exception, call.Capture), Operation.ListModels);
        }

        return new AiModelListResult(true, models);
    }

    public void Dispose() => _transport.Dispose();

    /// <summary>
    /// SDK 的基底網址（它在後面加上 <c>/v1/…</c>）。防禦性地再次檢查設定已經保證的條件：明文的 <c>http</c> 只能用於回送位址，
    /// 否則金鑰與郵件內容會以明文離開這台電腦。
    /// </summary>
    private static string BaseUrl(AiConnection connection)
    {
        if (connection.Kind != AiProviderKind.Anthropic)
        {
            throw new ArgumentException("The connection is not for an Anthropic endpoint.", nameof(connection));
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

        return baseAddress.AbsoluteUri.TrimEnd('/');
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

    /// <summary>SDK 呼叫可能擲出、要對應成 <see cref="AiModelException"/> 的例外（呼叫端的取消另外處理）。</summary>
    private static bool IsCallFailure(Exception exception) =>
        exception is AnthropicException or HttpRequestException or IOException or JsonException or OperationCanceledException;

    private static string? RawString(IReadOnlyDictionary<string, JsonElement> raw, string name) =>
        raw.TryGetValue(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private async IAsyncEnumerable<AiStreamEvent> StreamCoreAsync(
        AiApiKey? key,
        string baseUrl,
        MessageCreateParams parameters,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var call = new Call(_transport, _time, key, baseUrl);
        var accumulator = new AnthropicResponseAccumulator();
        List<AiStreamEvent> events = [];
        IAsyncEnumerator<BetaRawMessageStreamEvent> stream = call.Client.Beta.Messages.CreateStreaming(parameters, cancellationToken).GetAsyncEnumerator(cancellationToken);
        await using (stream.ConfigureAwait(false))
        {
            while (!accumulator.IsCompleted)
            {
                if (!await MoveNextAsync(stream, call.Capture, cancellationToken).ConfigureAwait(false))
                {
                    // 正常關閉但沒有訊息結束事件：結果不完整
                    throw Fail(AnthropicErrors.StreamEndedEarly(call.Capture), Operation.Messages);
                }

                JsonElement data = stream.Current.Json;
                Apply(() => accumulator.AddEvent(data, events));
                foreach (AiStreamEvent item in events)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    yield return item;
                }

                events.Clear();
            }
        }
    }

    private async IAsyncEnumerable<AiStreamEvent> CompleteCoreAsync(
        AiApiKey? key,
        string baseUrl,
        MessageCreateParams parameters,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var call = new Call(_transport, _time, key, baseUrl);
        BetaMessage message;
        try
        {
            message = await call.Client.Beta.Messages.Create(parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsCallFailure(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Fail(AnthropicErrors.FromException(exception, call.Capture), Operation.Messages);
        }

        var accumulator = new AnthropicResponseAccumulator();
        List<AiStreamEvent> events = [];
        Apply(() => accumulator.AddMessage(message.RawData, events));
        foreach (AiStreamEvent item in events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }
    }

    private async Task<bool> MoveNextAsync(IAsyncEnumerator<BetaRawMessageStreamEvent> stream, AnthropicResponseCapture capture, CancellationToken cancellationToken)
    {
        try
        {
            return await stream.MoveNextAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (IsCallFailure(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Fail(AnthropicErrors.FromException(exception, capture), Operation.Messages);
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
            throw Fail(exception, Operation.Messages);
        }
        catch (InvalidOperationException)
        {
            // 例如字串中有不成對的 UTF-16 代理字元跳脫序列
            throw Fail(AnthropicErrors.InvalidResponse("The response contains text that cannot be decoded."), Operation.Messages);
        }
    }

    private AiModelException Fail(AiModelException exception, Operation operation)
    {
        RequestFailed(_logger, operation, exception.Kind, exception.StatusCode);
        return exception;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Anthropic {Operation} failed: {Kind} (status {StatusCode})")]
    private static partial void RequestFailed(ILogger logger, Operation operation, AiFailureKind kind, int? statusCode);

    private enum Operation
    {
        Messages,
        ListModels,
    }

    /// <summary>一次呼叫的 SDK 用戶端，與記錄回應狀態的處理常式；處置時不關閉共用的連線。</summary>
    private sealed class Call : IDisposable
    {
        private readonly HttpClient _http;

        public Call(HttpMessageHandler transport, TimeProvider time, AiApiKey? key, string baseUrl)
        {
            Capture = new AnthropicResponseCapture(transport, time);
            _http = new HttpClient(Capture, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            Client = new AnthropicClient
            {
                HttpClient = _http,
                BaseUrl = baseUrl,

                // 兩者都明確設定（沒有金鑰時都是 null）：只清除其中一個時，SDK 仍會從環境變數讀取另一個並送出；
                // 明確設定之後也不讀取設定檔或工作負載身分的認證
                AuthToken = null,
                ApiKey = key?.Value,
                MaxRetries = 0,
                Timeout = SdkTimeout,
                OpenTelemetry = false,
            };
        }

        public AnthropicResponseCapture Capture { get; }

        public AnthropicClient Client { get; }

        public void Dispose()
        {
            Client.Dispose();
            _http.Dispose();
            Capture.Dispose();
        }
    }
}
